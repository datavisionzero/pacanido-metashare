using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.HashModeration;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>
/// One archived record in the archive list for Moderators and Administrators: the current archival with its reason,
/// cause, time, and acting member, the retention deadline, whether an open request defers deletion, whether the
/// deadline has passed, and whether reactivation needs a new OSHash.
/// </summary>
public sealed record ArchiveListItem(
    string RecordId,
    string Type,
    string Title,
    int Revision,
    string Cause,
    string Reason,
    DateTimeOffset ArchivedAt,
    MemberRef? ArchivedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RetainUntil,
    bool Expired,
    bool DeletionDeferred,
    bool RequiresOshash,
    bool ReactivationOpen,
    int OpenReassignmentRequests);

public sealed record ArchiveList(IReadOnlyList<ArchiveListItem> Items, string? NextCursor);

/// <summary>One archival in a record's archive history, with how and why it ended.</summary>
public sealed record ArchiveHistoryEntry(
    string Cause,
    string Reason,
    DateTimeOffset ArchivedAt,
    MemberRef? ArchivedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SubmissionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemberRef? EndedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndKind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EndReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? EndedSubmissionId);

/// <summary>A reserved file version of an archived video: its association, hash, details, counts, and whether a reassignment is requested.</summary>
public sealed record ReservedVersionView(
    long AssociationId,
    string VersionId,
    string Oshash,
    string? Label,
    long? FileSize,
    int? Width,
    int? Height,
    double? DurationSeconds,
    int Confirmations,
    int OpenReports,
    bool ReassignmentRequested);

/// <summary>The archive page of one record for Moderators and Administrators.</summary>
public sealed record ArchiveDetail(ArchiveListItem Archival, JsonObject Document, IReadOnlyList<ArchiveHistoryEntry> History, IReadOnlyList<ReservedVersionView> ReservedVersions);

/// <summary>
/// What a Contributor may see of an archived record during a duplicate check, enough to request reactivation without
/// reentering the metadata: its type, revision, and document, whether reactivation needs a new OSHash, and whether a
/// reactivation is already pending. Moderation details (reason, acting member, reserved hashes) stay hidden.
/// </summary>
public sealed record ArchivedRecordView(string RecordId, string Type, string Title, int Revision, JsonObject Document, bool RequiresOshash, bool ReactivationOpen);

/// <summary>Reads of the internal archive. Browsing it is for Moderators and Administrators only; Contributors can open one archived record by ID.</summary>
public sealed class ArchiveQueries(MetashareDbContext db, TimeProvider clock, CatalogQueries queries, ContentReports.PublishedContent content)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;

    public async Task<ArchiveList> ListAsync(Actor actor, string? type, string? cause, string? q, string? cursor, int? pageSize, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        var size = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
        var query = db.Set<RecordArchivalEntity>().AsNoTracking().Where(a => a.EndedAt == null)
            .Join(db.Set<RecordEntity>().Where(r => r.State == RecordStates.Archived), a => a.RecordId, r => r.Id, (a, r) => new { a, r });
        if (!string.IsNullOrEmpty(type))
        {
            if (!RecordTypes.TryParse(type, out var parsed))
            {
                throw new MetashareException(ErrorKind.BadRequest, "invalid_type", "Filter by video, person, studio, category, genre, tag, or source.");
            }
            var wire = parsed.ToWire();
            query = query.Where(x => x.r.Type == wire);
        }
        if (!string.IsNullOrEmpty(cause))
        {
            if (!ArchiveCauses.IsKnown(cause))
            {
                throw new MetashareException(ErrorKind.BadRequest, "invalid_cause", "Filter by manual or last_version_lost.");
            }
            query = query.Where(x => x.a.Cause == cause);
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var key = NameNormalizer.Normalize(q);
            query = query.Where(x => x.r.SortKey.Contains(key));
        }
        if (ParseCursor(cursor) is { } after)
        {
            query = query.Where(x => x.a.ArchivedAt < after.At || (x.a.ArchivedAt == after.At && x.a.Id < after.Id));
        }
        var rows = await query.OrderByDescending(x => x.a.ArchivedAt).ThenByDescending(x => x.a.Id).Take(size + 1).ToListAsync(cancellationToken);
        var page = rows.Take(size).ToList();
        var items = await ItemsAsync(page.Select(x => (x.a, x.r)).ToList(), cancellationToken);
        var next = rows.Count > size ? $"{page[^1].a.ArchivedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{page[^1].a.Id.ToString(CultureInfo.InvariantCulture)}" : null;
        return new ArchiveList(items, next);
    }

    public async Task<ArchiveDetail> GetAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        var (archival, record) = await LoadArchivedAsync(recordId, cancellationToken);
        var item = (await ItemsAsync([(archival, record)], cancellationToken))[0];
        var history = await db.Set<RecordArchivalEntity>().AsNoTracking().Where(a => a.RecordId == recordId)
            .OrderByDescending(a => a.ArchivedAt).ThenByDescending(a => a.Id).ToListAsync(cancellationToken);
        var names = await UsernamesAsync(history.SelectMany(h => new[] { h.ArchivedBy, h.EndedBy }), cancellationToken);
        var reserved = new List<ReservedVersionView>();
        if (record.Type == RecordType.Video.ToWire())
        {
            var live = await db.Set<HashAssociationEntity>().AsNoTracking()
                .Where(a => a.VideoId == recordId && a.State == AssociationStates.Live).OrderBy(a => a.Id).ToListAsync(cancellationToken);
            var ids = live.Select(a => a.Id).ToArray();
            var counts = await queries.ConfirmationCountsAsync(ids, cancellationToken);
            var reports = await db.Set<HashReportEntity>().AsNoTracking()
                .Where(r => ids.Contains(r.AssociationId) && r.Status == HashReportStatuses.Open)
                .GroupBy(r => r.AssociationId).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
            var hashes = live.Select(a => a.Hash).ToArray();
            var requested = (await db.Set<RequestClaimEntity>().AsNoTracking()
                .Where(c => c.Kind == RequestClaimKinds.Reassignment && hashes.Contains(c.Hash!)).Select(c => c.Hash!).ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);
            var versions = await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => v.VideoId == recordId)
                .ToDictionaryAsync(v => v.Id, StringComparer.Ordinal, cancellationToken);
            reserved.AddRange(live.Select(a =>
            {
                var v = versions[a.VersionId];
                return new ReservedVersionView(a.Id, a.VersionId, a.Hash, v.Label, v.FileSize, v.Width, v.Height, v.DurationSeconds,
                    counts.GetValueOrDefault(a.Id), reports.GetValueOrDefault(a.Id), requested.Contains(a.Hash));
            }));
        }
        return new ArchiveDetail(item, JsonNode.Parse(record.Document)!.AsObject(),
            [.. history.Select(h => new ArchiveHistoryEntry(h.Cause, h.Reason, h.ArchivedAt, Ref(names, h.ArchivedBy), h.SubmissionId,
                h.EndedAt, Ref(names, h.EndedBy), h.EndKind, h.EndReason, h.EndedSubmissionId))],
            reserved);
    }

    /// <summary>
    /// One archived record for a Contributor who found it during a duplicate check. They cannot browse or search the
    /// archive; they need the ID the duplicate check named.
    /// </summary>
    public async Task<ArchivedRecordView> GetForContributorAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ContributeChanges);
        var (archival, record) = await LoadArchivedAsync(recordId, cancellationToken);
        // Content a reviewer hid stays hidden in the archive too; a withheld record is not found (decision record 0021).
        if ((await content.SnapshotAsync(cancellationToken)).IsWithheld(record.Id))
        {
            throw MetashareException.NotFound("record_not_found", "This record does not exist in the archive.");
        }
        var type = RecordTypes.Parse(record.Type);
        var reactivationOpen = await db.Set<RecordLockEntity>().AnyAsync(l => l.RecordId == recordId, cancellationToken);
        return new ArchivedRecordView(record.Id, record.Type, RecordDocuments.Deserialize(type, record.Document).Label, record.Revision,
            await content.FilterAsync(record.Id, type, JsonNode.Parse(record.Document)!.AsObject(), cancellationToken),
            type == RecordType.Video && archival.Cause == ArchiveCauses.LastVersionLost, reactivationOpen);
    }

    /// <summary>Whether an open request protects the archived record from deletion: a reactivation, or a reassignment of one of its reserved hashes.</summary>
    public static async Task<bool> HasDeferringRequestAsync(MetashareDbContext db, string recordId, CancellationToken cancellationToken)
    {
        if (await db.Set<RecordLockEntity>().AnyAsync(l => l.RecordId == recordId, cancellationToken))
        {
            return true;
        }
        var hashes = db.Set<HashAssociationEntity>().Where(a => a.VideoId == recordId && a.State == AssociationStates.Live).Select(a => a.Hash);
        return await db.Set<RequestClaimEntity>().AnyAsync(c => c.Kind == RequestClaimKinds.Reassignment && hashes.Contains(c.Hash!), cancellationToken);
    }

    public static MetashareException NotInArchive() =>
        MetashareException.NotFound("record_not_found", "This record is not in the archive.");

    private async Task<(RecordArchivalEntity Archival, RecordEntity Record)> LoadArchivedAsync(string recordId, CancellationToken cancellationToken)
    {
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId && r.State == RecordStates.Archived, cancellationToken)
            ?? throw NotInArchive();
        var archival = await db.Set<RecordArchivalEntity>().AsNoTracking().SingleOrDefaultAsync(a => a.RecordId == recordId && a.EndedAt == null, cancellationToken)
            ?? throw NotInArchive();
        return (archival, record);
    }

    private async Task<List<ArchiveListItem>> ItemsAsync(IReadOnlyList<(RecordArchivalEntity Archival, RecordEntity Record)> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.Record.Id).ToArray();
        var locked = (await db.Set<RecordLockEntity>().AsNoTracking().Where(l => ids.Contains(l.RecordId)).Select(l => l.RecordId).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var reassignments = await db.QueryAsync("""
            SELECT a.video_id, count(*)::int
            FROM request_claims c JOIN hash_associations a ON a.hash = c.hash AND a.state = 'live'
            WHERE c.kind = 'reassignment' AND a.video_id = ANY(@ids)
            GROUP BY a.video_id
            """, r => (Id: r.GetString(0), Count: r.GetInt32(1)), cancellationToken, RawSql.Param("ids", ids));
        var requestCounts = reassignments.ToDictionary(r => r.Id, r => r.Count, StringComparer.Ordinal);
        var names = await UsernamesAsync(rows.Select(r => r.Archival.ArchivedBy), cancellationToken);
        var now = clock.GetUtcNow();
        return [.. rows.Select(row =>
        {
            var (a, r) = row;
            var type = RecordTypes.Parse(r.Type);
            var open = requestCounts.GetValueOrDefault(r.Id);
            var deferring = locked.Contains(r.Id) || open > 0;
            return new ArchiveListItem(r.Id, r.Type, RecordDocuments.Deserialize(type, r.Document).Label, r.Revision, a.Cause, a.Reason, a.ArchivedAt,
                Ref(names, a.ArchivedBy), a.RetainUntil, ArchiveRetention.IsExpired(a.RetainUntil, now), deferring && a.RetainUntil is not null,
                type == RecordType.Video && a.Cause == ArchiveCauses.LastVersionLost, locked.Contains(r.Id), open);
        })];
    }

    private async Task<Dictionary<Guid, string>> UsernamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var values = ids.OfType<Guid>().Distinct().ToArray();
        return await db.Set<MemberEntity>().AsNoTracking().Where(m => values.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Username, cancellationToken);
    }

    private static MemberRef? Ref(Dictionary<Guid, string> names, Guid? id) =>
        id is { } value ? new MemberRef(names.GetValueOrDefault(value, SubmissionViews.DeletedUser)) : null;

    private static (DateTimeOffset At, long Id)? ParseCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return null;
        }
        var parts = cursor.Split('.');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor", "Use the cursor of the previous page.");
        }
        return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }
}
