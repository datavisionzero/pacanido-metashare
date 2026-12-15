using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using static Metashare.Server.Data.RawSql;

namespace Metashare.Server.Features.SourceApi;

/// <summary>A serialized source API response, measured with the same settings it is sent with.</summary>
public sealed record SourcePayload(byte[] Utf8)
{
    public static SourcePayload Of(JsonNode node) => new(Encoding.UTF8.GetBytes(SourceDocuments.Serialize(node)));

    public IResult ToResult() => Results.Bytes(Utf8, "application/json");
}

/// <summary>
/// Remote Lookup. Submitted hashes are used only to answer the current request and are then discarded: they are never
/// logged, cached, stored, or counted per value. A lookup never adds a hash, creates a submission, or confirms a match.
/// No collection is indexed by a submitted value, so no lookup exception names one, and <see cref="LookupBoundary"/>
/// strips the messages of any unexpected exception before it can be logged.
/// </summary>
public sealed class LookupService(MetashareDbContext db, CatalogQueries queries, UsageTally tally, ProfileStore profiles, ContentReports.ContentRestrictions restrictions)
{
    public const int RetryAfterSeconds = 5;

    public Task<SourcePayload> LookupAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken) =>
        LookupBoundary.RunAsync(() => LookupCoreAsync(actor, body, cancellationToken));

    public Task<SourcePayload> LookupBatchAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken) =>
        LookupBoundary.RunAsync(() => LookupBatchCoreAsync(actor, body, cancellationToken));

    private async Task<SourcePayload> LookupCoreAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        var request = SourceRequests.ParseLookup(body);
        tally.HashChecks += 1;
        if (request.OsHash is null)
        {
            tally.Misses += 1;
            throw NoMatch();
        }
        IReadOnlyDictionary<string, JsonObject> found;
        try
        {
            found = await FindAsync([request.OsHash], cancellationToken);
        }
        catch (Exception ex) when (IsTemporary(ex))
        {
            throw new MetashareException(ErrorKind.Unavailable, "temporarily_unavailable", "Lookups are temporarily unavailable. Try again shortly.")
            {
                RetryAfterSeconds = RetryAfterSeconds,
            };
        }
        if (!found.TryGetValue(request.OsHash, out var match))
        {
            tally.Misses += 1;
            throw NoMatch();
        }
        tally.Matches += 1;
        return SourcePayload.Of(match);
    }

    private async Task<SourcePayload> LookupBatchCoreAsync(Actor actor, JsonNode? body, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        var items = SourceRequests.ParseBatch(body);
        tally.HashChecks += items.Count;
        var hashes = items.Where(i => i.OsHash is not null).Select(i => i.OsHash!).Distinct(StringComparer.Ordinal).ToArray();
        IReadOnlyDictionary<string, JsonObject>? found = null;
        try
        {
            found = await FindAsync(hashes, cancellationToken);
        }
        catch (Exception ex) when (IsTemporary(ex))
        {
            // Every item that could have matched is a temporary failure, never a miss.
        }

        // Serialized match documents, shared by items with the same hash and looked up by item ID afterward.
        var serialized = new Dictionary<string, string>(StringComparer.Ordinal);
        var matchById = new Dictionary<int, string>();
        var candidates = items.Select(item =>
        {
            if (item.Malformed)
            {
                return new BatchCandidate(item.Id, BatchStatus.Error);
            }
            if (item.OsHash is null)
            {
                return new BatchCandidate(item.Id, BatchStatus.Missing);
            }
            if (found is null)
            {
                return new BatchCandidate(item.Id, BatchStatus.Retry);
            }
            if (!found.TryGetValue(item.OsHash, out var match))
            {
                return new BatchCandidate(item.Id, BatchStatus.Missing);
            }
            if (!serialized.TryGetValue(item.OsHash, out var json))
            {
                json = SourceDocuments.Serialize(match);
                serialized.Add(item.OsHash, json);
            }
            matchById.Add(item.Id, json);
            return new BatchCandidate(item.Id, BatchStatus.Match, Encoding.UTF8.GetByteCount(json));
        }).ToList();

        var budgeted = BatchBudget.Apply(candidates);
        var builder = new StringBuilder("{\"results\":[");
        for (var i = 0; i < budgeted.Count; i++)
        {
            var (id, status) = budgeted[i];
            if (i > 0)
            {
                builder.Append(',');
            }
            builder.Append("{\"id\":").Append(id.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(",\"status\":\"");
            switch (status)
            {
                case BatchStatus.Match when matchById.TryGetValue(id, out var json):
                    tally.Matches += 1;
                    builder.Append("match\",\"match\":").Append(json).Append('}');
                    break;
                case BatchStatus.Missing:
                    tally.Misses += 1;
                    builder.Append("missing\"}");
                    break;
                case BatchStatus.Error:
                    builder.Append("error\"}");
                    break;
                default:
                    builder.Append("retry\"}");
                    break;
            }
        }
        builder.Append("]}");
        return new SourcePayload(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    /// <summary>The match document for each known hash. Unknown hashes simply have no entry.</summary>
    private async Task<IReadOnlyDictionary<string, JsonObject>> FindAsync(string[] hashes, CancellationToken cancellationToken)
    {
        if (hashes.Length == 0)
        {
            return new Dictionary<string, JsonObject>();
        }
        // Only live associations of published videos match: a blocked hash and a hash reserved for an archived video miss.
        var rows = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => a.Algorithm == OsHash.Algorithm && a.State == AssociationStates.Live && hashes.Contains(a.Hash))
            .Where(a => !db.Set<HashModeration.HashBlockEntity>().Any(b => b.Algorithm == a.Algorithm && b.Hash == a.Hash && b.LiftedAt == null))
            .Join(db.Set<VideoVersionEntity>().Where(v => v.State == VersionStates.Published),
                a => new { a.VideoId, a.VersionId }, v => new { v.VideoId, VersionId = v.Id }, (a, v) => new { a, v })
            .Join(db.Set<RecordEntity>().Where(r => r.State == RecordStates.Published && r.Type == "video"),
                av => av.a.VideoId, r => r.Id, (av, r) => new { av.a, av.v, r })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return new Dictionary<string, JsonObject>();
        }
        // A withheld video misses like an unknown one; hidden values leave the match document.
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        rows = [.. rows.Where(r => !snapshot.IsWithheld(r.r.Id))];
        var minimum = await queries.MinimumConfirmationsAsync(cancellationToken);
        var counts = await queries.ConfirmationCountsAsync([.. rows.Select(r => r.a.Id)], cancellationToken);
        var profile = await profiles.GetActiveAsync(cancellationToken);
        // A live hash is unique, so TryAdd never skips a row; unlike ToDictionary it cannot name a hash in an exception.
        var found = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var live = new LiveVersion(row.v, row.a, counts.GetValueOrDefault(row.a.Id));
            found.TryAdd(row.a.Hash, SourceDocuments.Match(
                row.r.Id,
                (VideoDocument)RecordDocuments.Deserialize(RecordType.Video, SourceRestrictions.Visible(snapshot, row.r.Id, RecordType.Video, row.r.Document)),
                CatalogQueries.Published(live),
                CatalogQueries.ConfidenceOf(live, minimum),
                profile.Id,
                profile.PublisherRevision));
        }
        return found;
    }

    /// <summary>
    /// Whether the database failed temporarily. EF Core's Npgsql execution strategy wraps transient errors such as a
    /// lock or statement timeout in an <see cref="InvalidOperationException"/>, so the whole chain is checked.
    /// </summary>
    private static bool IsTemporary(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException or TimeoutException)
            {
                return true;
            }
        }
        return false;
    }

    private static MetashareException NoMatch() =>
        MetashareException.NotFound("no_match", "No published file version matches this file.");
}

/// <summary>
/// Live catalog browsing and search for the seven collections. Videos are ordered by release date ascending with
/// undated videos last, then title and ID; other collections by name and ID; search by relevance with the ID as
/// tie-breaker. Cursors are bound to the selection. A page stays within 2 MiB and may end early with a cursor.
/// </summary>
public sealed class SourceCatalogService(MetashareDbContext db, CatalogQueries queries, ProfileStore profiles, ContentReports.ContentRestrictions restrictions)
{
    public const int PageByteLimit = 2 * 1024 * 1024;

    /// <summary>Room for the envelope and a cursor of up to 1,024 characters.</summary>
    private const int PageReserve = 1200;

    public async Task<SourcePayload> QueryAsync(Actor actor, string operation, JsonNode? body, CancellationToken cancellationToken)
    {
        actor.RequireScope(ApiKeyScope.Read);
        var query = SourceRequests.ParseQuery(operation, body);
        var position = query.Cursor is null ? null : SourceCursor.Decode(query, query.Cursor);

        IReadOnlyList<RecordEntity> rows;
        var offset = 0;
        if (operation == "search")
        {
            offset = position is null ? 0 : ReadOffset(position);
            var (ids, _) = await queries.SearchAsync(query.Type, query.Query!, query.From, query.To, offset, query.Limit + 1, cancellationToken);
            rows = await queries.LoadAsync(ids, cancellationToken);
        }
        else
        {
            rows = await BrowseAsync(query, position, cancellationToken);
        }

        var more = rows.Count > query.Limit;
        var page = rows.Take(query.Limit).ToList();
        var versions = query.Type == RecordType.Video
            ? await queries.LoadVersionsAsync([.. page.Select(r => r.Id)], cancellationToken)
            : null;

        var profile = await profiles.GetActiveAsync(cancellationToken);
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        var items = new JsonArray();
        var used = PageReserve;
        RecordEntity? last = null;
        foreach (var row in page)
        {
            var item = ItemFor(query.Type, row, snapshot, versions, profile);
            var size = SourceDocuments.ByteSize(item) + 1;
            if (items.Count > 0 && used + size > PageByteLimit)
            {
                // The page is full. A shorter page still carries a cursor.
                more = true;
                break;
            }
            used += size;
            items.Add(item);
            last = row;
        }

        var response = new JsonObject { ["items"] = items };
        if (more && last is not null)
        {
            var next = operation == "search"
                ? new JsonArray(offset + items.Count)
                : KeysetOf(query.Type, last);
            response["nextCursor"] = SourceCursor.Encode(query, next);
        }
        return SourcePayload.Of(response);
    }

    private async Task<IReadOnlyList<RecordEntity>> BrowseAsync(SourceQuery query, JsonArray? position, CancellationToken cancellationToken)
    {
        string sql;
        // Withheld records are skipped in SQL, so pages and cursors stay exact.
        var withheld = (await restrictions.CurrentAsync(cancellationToken)).WithheldIds;
        var parameters = new List<NpgsqlParameter>
        {
            Param("withheld", withheld),
            Param("type", query.Type.ToWire()),
            Param("limit", query.Limit + 1),
            Param("hasCursor", position is not null),
        };
        if (query.Type == RecordType.Video)
        {
            // Undated positions carry no day: Npgsql writes DateOnly.MinValue as -infinity, which would not match the coalesced column.
            var (undated, day, sortKey, id) = position is null ? (false, (DateOnly?)null, "", "") : ReadVideoKeyset(position);
            parameters.AddRange(
            [
                Param("from", NpgsqlDbType.Date, query.From),
                Param("to", NpgsqlDbType.Date, query.To),
                Param("undated", undated),
                Param("day", NpgsqlDbType.Date, day),
                Param("sortKey", sortKey),
                Param("id", id),
            ]);
            sql = """
                SELECT * FROM records
                WHERE type = @type AND state = 'published' AND NOT (id = ANY(@withheld))
                  AND (@from::date IS NULL OR published_on >= @from::date)
                  AND (@to::date IS NULL OR published_on <= @to::date)
                  AND (NOT @hasCursor OR ROW(published_on IS NULL, coalesce(published_on, DATE '0001-01-01'), sort_key COLLATE "C", id COLLATE "C")
                      > ROW(@undated, coalesce(@day::date, DATE '0001-01-01'), @sortKey, @id))
                ORDER BY published_on IS NULL, coalesce(published_on, DATE '0001-01-01'), sort_key COLLATE "C", id COLLATE "C"
                LIMIT @limit
                """;
        }
        else
        {
            var (sortKey, id) = position is null ? ("", "") : ReadNamedKeyset(position);
            parameters.AddRange([Param("sortKey", sortKey), Param("id", id)]);
            sql = """
                SELECT * FROM records
                WHERE type = @type AND state = 'published' AND NOT (id = ANY(@withheld))
                  AND (NOT @hasCursor OR ROW(sort_key COLLATE "C", id COLLATE "C") > ROW(@sortKey, @id))
                ORDER BY sort_key COLLATE "C", id COLLATE "C"
                LIMIT @limit
                """;
        }
        return await db.Set<RecordEntity>().FromSqlRaw(sql, [.. parameters]).AsNoTracking().ToListAsync(cancellationToken);
    }

    private static JsonObject ItemFor(RecordType type, RecordEntity row, ContentReports.RestrictionSnapshot snapshot, ILookup<string, LiveVersion>? versions, ActiveProfile profile)
    {
        var document = RecordDocuments.Deserialize(type, SourceRestrictions.Visible(snapshot, row.Id, type, row.Document));
        return document is VideoDocument video
            ? SourceDocuments.CatalogVideo(row.Id, video, versions![row.Id].Select(CatalogQueries.Published), profile.Id, profile.PublisherRevision)
            : SourceDocuments.Named(row.Id, (NamedRecordDocument)document);
    }

    private static JsonArray KeysetOf(RecordType type, RecordEntity row) => type == RecordType.Video
        ? new JsonArray(row.PublishedOn is null, row.PublishedOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "", row.SortKey, row.Id)
        : new JsonArray(row.SortKey, row.Id);

    private static int ReadOffset(JsonArray position) =>
        position.Count == 1 && position[0] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var offset) && offset >= 0
            ? offset
            : throw InvalidCursor();

    private static (bool, DateOnly?, string, string) ReadVideoKeyset(JsonArray position)
    {
        if (position.Count == 4 && position[0] is JsonValue u && u.TryGetValue<bool>(out var undated)
            && Text(position[1]) is { } day && Text(position[2]) is { } sortKey && Text(position[3]) is { } id)
        {
            if (undated && day.Length == 0)
            {
                return (true, null, sortKey, id);
            }
            if (!undated && RecordValidator.TryParseDate(day, out var date))
            {
                return (false, date, sortKey, id);
            }
        }
        throw InvalidCursor();
    }

    private static (string, string) ReadNamedKeyset(JsonArray position) =>
        position.Count == 2 && Text(position[0]) is { } sortKey && Text(position[1]) is { } id ? (sortKey, id) : throw InvalidCursor();

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static MetashareException InvalidCursor() =>
        new(ErrorKind.BadRequest, "invalid_cursor", "The cursor is invalid or belongs to a different collection, operation, query, or filter.");
}

/// <summary>The stored document as the Metadata Source API returns it, without content hidden after a report.</summary>
internal static class SourceRestrictions
{
    /// <summary>
    /// Unchanged while nothing is restricted. A stored document that is not an object fails as a
    /// <see cref="System.Text.Json.JsonException"/>, like deserialization does, so the lookup boundary treats it alike.
    /// </summary>
    public static string Visible(ContentReports.RestrictionSnapshot snapshot, string recordId, RecordType type, string document) =>
        snapshot.IsEmpty
            ? document
            : snapshot.Filter(recordId, type, JsonNode.Parse(document) as JsonObject
                ?? throw new System.Text.Json.JsonException("The stored record document is not an object.")).ToJsonString();
}
