using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Core.Security;

namespace Metashare.Core.Catalog;

/// <summary>
/// A single lookup. <paramref name="OsHash"/> is null when the client sent only algorithms the share does not support,
/// which can never match. The hash lives only in this request object and is never logged or stored.
/// </summary>
public sealed record LookupRequest(string? OsHash);

/// <summary>One batch item. <paramref name="Malformed"/> marks a permanent item failure, reported as <c>error</c>.</summary>
public sealed record BatchItem(int Id, string? OsHash, bool Malformed);

/// <summary>One page of the only synchronized collection, the hash index.</summary>
public sealed record SyncRequest(int Limit, string? Cursor);

/// <summary>A live catalog or search request.</summary>
public sealed record SourceQuery(string Operation, RecordType Type, int Limit, string? Query, DateOnly? From, DateOnly? To, string? Cursor)
{
    public bool HasDateFilter => From is not null || To is not null;
}

/// <summary>
/// Strict parsing of Metadata Source API request bodies against the pinned OpenAPI schemas. Error messages never echo
/// submitted values, so an unknown hash cannot reach an error response, a log, or a trace.
/// </summary>
public static class SourceRequests
{
    public const int MaxBatchItems = 100;
    public const int MaxBatchId = 99;
    public const int MaxBatchBodyBytes = 64 * 1024;
    public const int MaxQueryLength = 200;
    public const int MaxCursorLength = 1024;
    public const int MaxLimit = 100;
    public const string HashIndexCollection = "hashIndex";

    public static SyncRequest ParseSync(JsonNode? body)
    {
        var root = body as JsonObject ?? throw Invalid("The request body must be a JSON object.");
        RequireOnly(root, "collection", "cursor", "limit");
        if (StringOf(root["collection"]) != HashIndexCollection)
        {
            throw Invalid("Only the hashIndex collection supports synchronization.");
        }
        return new SyncRequest(ParseLimit(root), ParseCursor(root));
    }

    public static string ParseVideoFetch(JsonNode? body)
    {
        var root = body as JsonObject ?? throw Invalid("The request body must be a JSON object.");
        RequireOnly(root, "id");
        var id = StringOf(root["id"]);
        if (string.IsNullOrWhiteSpace(id) || Accounts.AccountRules.CountCharacters(id) > 200 || id.Any(char.IsControl))
        {
            throw Invalid("Send a nonblank video ID of 1 to 200 characters without control characters.");
        }
        return id;
    }

    public static LookupRequest ParseLookup(JsonNode? body)
    {
        var root = body as JsonObject ?? throw Invalid("The request body must be a JSON object with hashes.");
        RequireOnly(root, "hashes");
        var (osHash, malformed) = ParseHashes(root["hashes"]);
        if (malformed)
        {
            throw Invalid("Send hashes with an OSHash of 16 lowercase hexadecimal digits.");
        }
        return new LookupRequest(osHash);
    }

    public static IReadOnlyList<BatchItem> ParseBatch(JsonNode? body)
    {
        var root = body as JsonObject ?? throw Invalid("The request body must be a JSON object with items.");
        RequireOnly(root, "items");
        if (root["items"] is not JsonArray items || items.Count is 0 or > MaxBatchItems)
        {
            throw Invalid($"Send 1 to {MaxBatchItems} items.");
        }
        var seen = new HashSet<int>();
        var result = new List<BatchItem>(items.Count);
        foreach (var node in items)
        {
            if (node is not JsonObject item)
            {
                throw Invalid("Each item must be an object with id and hashes.");
            }
            RequireOnly(item, "id", "hashes");
            if (item["id"] is not JsonValue idValue || idValue.GetValueKind() != JsonValueKind.Number
                || !idValue.TryGetValue<int>(out var id) || id is < 0 or > MaxBatchId)
            {
                throw Invalid($"Each item needs an integer id from 0 to {MaxBatchId}.");
            }
            if (!seen.Add(id))
            {
                throw Invalid("Each item id may appear only once in a batch.");
            }
            if (item["hashes"] is not JsonObject)
            {
                throw Invalid("Each item needs a hashes object.");
            }
            var (osHash, malformed) = ParseHashes(item["hashes"]);
            result.Add(new BatchItem(id, osHash, malformed));
        }
        return result;
    }

    public static SourceQuery ParseQuery(string operation, JsonNode? body)
    {
        var search = operation == "search";
        var root = body as JsonObject ?? throw Invalid("The request body must be a JSON object.");
        if (search)
        {
            RequireOnly(root, "collection", "limit", "cursor", "query", "filters");
        }
        else
        {
            RequireOnly(root, "collection", "limit", "cursor", "filters");
        }
        if (!RecordTypes.TryParseCollection(StringOf(root["collection"]), out var type))
        {
            throw Invalid("Choose a supported collection.");
        }
        var limit = ParseLimit(root);
        var cursor = ParseCursor(root);
        string? query = null;
        if (search)
        {
            query = StringOf(root["query"]);
            if (query is not { Length: > 0 } || Accounts.AccountRules.CountCharacters(query) > MaxQueryLength)
            {
                throw Invalid($"Send a search query of 1 to {MaxQueryLength} characters.");
            }
        }
        DateOnly? from = null, to = null;
        if (root.ContainsKey("filters"))
        {
            if (type != RecordType.Video)
            {
                throw Invalid("Filters are supported only for videos.");
            }
            if (root["filters"] is not JsonObject filters || filters.Count == 0)
            {
                throw Invalid("Send filters with publishedFrom, publishedTo, or both.");
            }
            RequireOnly(filters, "publishedFrom", "publishedTo");
            from = ParseFilterDate(filters, "publishedFrom");
            to = ParseFilterDate(filters, "publishedTo");
            if (from > to)
            {
                throw Invalid("publishedFrom must not be after publishedTo.");
            }
        }
        return new SourceQuery(operation, type, limit, query, from, to, cursor);
    }

    public static MetashareException Invalid(string message) => new(ErrorKind.BadRequest, "invalid_request", message);

    private static int ParseLimit(JsonObject root)
    {
        if (root["limit"] is not JsonValue limitValue || limitValue.GetValueKind() != JsonValueKind.Number
            || !limitValue.TryGetValue<int>(out var limit) || limit is < 1 or > MaxLimit)
        {
            throw Invalid($"Send a limit from 1 to {MaxLimit}.");
        }
        return limit;
    }

    private static string? ParseCursor(JsonObject root)
    {
        if (!root.ContainsKey("cursor"))
        {
            return null;
        }
        var cursor = StringOf(root["cursor"]);
        return !string.IsNullOrEmpty(cursor) && Accounts.AccountRules.CountCharacters(cursor) <= MaxCursorLength
            ? cursor : throw Invalid("The cursor is invalid.");
    }

    private static (string? OsHash, bool Malformed) ParseHashes(JsonNode? node)
    {
        if (node is not JsonObject hashes)
        {
            throw Invalid("Send a hashes object.");
        }
        string? osHash = null;
        var malformed = hashes.Count == 0;
        foreach (var (name, value) in hashes)
        {
            var text = StringOf(value);
            switch (name)
            {
                case OsHash.Algorithm:
                    if (OsHash.IsValid(text))
                    {
                        osHash = text;
                    }
                    else
                    {
                        malformed = true;
                    }
                    break;
                case "sha256":
                    // Accepted by the schema but not supported by this share, so it can never match.
                    malformed |= text is null || text.Length != 64 || !text.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
                    break;
                default:
                    throw Invalid("Hashes may contain only oshash and sha256.");
            }
        }
        return (malformed ? null : osHash, malformed);
    }

    private static DateOnly? ParseFilterDate(JsonObject filters, string name)
    {
        if (!filters.ContainsKey(name))
        {
            return null;
        }
        return RecordValidator.TryParseDate(StringOf(filters[name]), out var date)
            ? date
            : throw Invalid($"Send {name} as a real date in the format yyyy-MM-dd.");
    }

    private static void RequireOnly(JsonObject node, params string[] allowed)
    {
        foreach (var (name, _) in node)
        {
            if (!allowed.Contains(name, StringComparer.Ordinal))
            {
                throw Invalid("The request contains an unsupported member.");
            }
        }
    }

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}

/// <summary>
/// Opaque paging cursors for live catalog and search. A cursor carries a binding to the operation, collection, query,
/// and filters, and the position after the last returned record. A cursor presented with a different selection is
/// rejected. The query itself is not in the cursor, only a digest of the selection.
/// </summary>
public static class SourceCursor
{
    public static string Binding(SourceQuery query)
    {
        var text = string.Join('\u001f', "v1", query.Operation, query.Type.ToCollection(), query.Query ?? "",
            query.From?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            query.To?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "");
        return Secrets.Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
    }

    public static string Encode(SourceQuery query, JsonArray position)
    {
        var payload = new JsonObject { ["b"] = Binding(query), ["p"] = position.DeepClone() };
        return Secrets.Base64Url(Encoding.UTF8.GetBytes(payload.ToJsonString()));
    }

    /// <summary>The position of a cursor that belongs to this selection, or an HTTP 400 error.</summary>
    public static JsonArray Decode(SourceQuery query, string cursor)
    {
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - (padded.Length % 4)) % 4);
            var payload = JsonNode.Parse(Convert.FromBase64String(padded)) as JsonObject;
            if (payload?["b"] is JsonValue binding && binding.GetValueKind() == JsonValueKind.String
                && string.Equals(binding.GetValue<string>(), Binding(query), StringComparison.Ordinal)
                && payload["p"] is JsonArray position)
            {
                return (JsonArray)position.DeepClone();
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException or InvalidOperationException)
        {
        }
        throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor",
            "The cursor is invalid or belongs to a different collection, operation, query, or filter.");
    }
}

public enum BatchStatus
{
    Match,
    Missing,
    Error,
    Retry,
}

/// <summary>One batch result before the size budget is applied. <paramref name="MatchBytes"/> is the serialized match size.</summary>
public sealed record BatchCandidate(int Id, BatchStatus Status, int MatchBytes = 0);

/// <summary>
/// The response size budget of a batch lookup: pacanido accepts 2 MiB per single result and 8 MiB per batch. Room for a
/// status entry of every item is reserved first, then matches are added while they fit. A match that does not fit is
/// deferred as <c>retry</c>, and a match too large for any response is a permanent <c>error</c>. A failure is never
/// reported as a miss.
/// </summary>
public static class BatchBudget
{
    public const int SingleResultLimit = 2 * 1024 * 1024;
    public const int BatchResponseLimit = 8 * 1024 * 1024;

    /// <summary>
    /// The most a complete video document may take, so that it fits a single lookup with the match envelope and the
    /// profile ID, and a catalog page of its own with the page envelope and a cursor of up to 1,024 characters.
    /// </summary>
    public const int DocumentLimit = SingleResultLimit - 2048;

    /// <summary>The largest status-only entry, <c>{"id":99,"status":"missing"},</c>, rounded up.</summary>
    public const int StatusEntryReserve = 32;

    private const int Envelope = 16;

    public static IReadOnlyList<(int Id, BatchStatus Status)> Apply(
        IReadOnlyList<BatchCandidate> candidates, int batchLimit = BatchResponseLimit, int singleLimit = SingleResultLimit)
    {
        var remaining = (long)batchLimit - Envelope - ((long)candidates.Count * StatusEntryReserve);
        var result = new List<(int, BatchStatus)>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (candidate.Status != BatchStatus.Match)
            {
                result.Add((candidate.Id, candidate.Status));
                continue;
            }
            if (candidate.MatchBytes > singleLimit)
            {
                result.Add((candidate.Id, BatchStatus.Error));
                continue;
            }
            // {"id":99,"status":"match","match":<match>},
            var extra = 36L + candidate.MatchBytes - StatusEntryReserve;
            if (extra <= remaining)
            {
                remaining -= Math.Max(0, extra);
                result.Add((candidate.Id, BatchStatus.Match));
            }
            else
            {
                result.Add((candidate.Id, BatchStatus.Retry));
            }
        }
        return result;
    }
}
