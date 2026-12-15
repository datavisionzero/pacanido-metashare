using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>A published record whose link blocks the archival: its ID, type, and primary name.</summary>
public sealed record ArchivalBlocker(string RecordId, string Type, string Name);

/// <summary>
/// An open submission that archival would close: <c>edit</c> for a submission that holds the record's lock,
/// <c>archival_request</c>, or <c>reassignment_request</c> for a request to move a reserved OSHash to this video.
/// </summary>
public sealed record ArchivalClosingSubmission(Guid SubmissionId, string Kind, MemberRef? Author, DateTimeOffset SubmittedAt);

/// <summary>A valid OSHash of the video that stays reserved for its version, and invisible to lookups, after archival.</summary>
public sealed record ArchivalReservedHash(string VersionId, string Oshash, string? Label, int Confirmations);

/// <summary>
/// What archiving a published record would do now (decision record 0019, "What blocks archival"). <c>blocked</c> and
/// <c>blockingLinkCount</c> tell whether published records still link to a non-video record. Moderators and
/// Administrators also get the blocking records (at most 50), the open submissions archival would close, the
/// reserved hashes of a video, and the retention deadline the archival would get (<c>retentionDays</c> 0 means
/// unlimited and has no deadline). Contributors get only the two link fields, without other members' pending work.
/// The preview changes nothing; archival and the approval of an archival request recheck everything in their own
/// transaction.
/// </summary>
public sealed record ArchivalPreview(
    string RecordId,
    string Type,
    string Title,
    bool Blocked,
    int BlockingLinkCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ArchivalBlocker>? BlockingRecords = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ClosingSubmissionCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ArchivalClosingSubmission>? ClosingSubmissions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ArchivalReservedHash>? ReservedHashes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetentionDays = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RetainUntil = null);

public static class ArchivalClosingKinds
{
    public const string Edit = "edit";
    public const string ArchivalRequest = "archival_request";
    public const string ReassignmentRequest = "reassignment_request";
}

/// <summary>Reads what blocks or follows the archival of a published record, before anyone tries it.</summary>
public sealed class ArchivalPreviewQueries(MetashareDbContext db, TimeProvider clock, CatalogQueries queries, ShareSettingsStore settings)
{
    public const int MaxBlockers = 50;

    public async Task<ArchivalPreview> GetAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ContributeChanges);
        var moderator = actor.Can(Permission.ModerateCatalog);
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken);
        if (record?.State == RecordStates.Archived && moderator)
        {
            throw ArchiveService.AlreadyArchivedError();
        }
        if (record is null || record.State != RecordStates.Published)
        {
            throw CatalogReadService.RecordNotFound();
        }
        var type = RecordTypes.Parse(record.Type);
        var title = RecordDocuments.Deserialize(type, record.Document).Label;

        // Only incoming links from published records block, and never for a video.
        var blockingCount = 0;
        IReadOnlyList<string> blockers = [];
        if (type != RecordType.Video)
        {
            blockingCount = (await db.QueryAsync("""
                SELECT count(DISTINCT l.record_id)::int
                FROM record_links l JOIN records r ON r.id = l.record_id
                WHERE l.target_id = @id AND r.state = 'published'
                """, r => r.GetInt32(0), cancellationToken, RawSql.Param("id", recordId)))[0];
            if (moderator && blockingCount > 0)
            {
                blockers = await ArchiveService.PublishedReferrersAsync(db, recordId, cancellationToken);
            }
        }
        if (!moderator)
        {
            return new ArchivalPreview(record.Id, record.Type, title, blockingCount > 0, blockingCount);
        }

        var blockerRows = await db.Set<RecordEntity>().AsNoTracking().Where(r => blockers.Contains(r.Id)).ToListAsync(cancellationToken);
        var blocking = blockerRows.OrderBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new ArchivalBlocker(r.Id, r.Type, RecordDocuments.Deserialize(RecordTypes.Parse(r.Type), r.Document).Label)).ToList();

        // The same submissions ArchiveService closes: those holding the record's lock, and the request claims on it.
        var editing = await db.Set<RecordLockEntity>().AsNoTracking().Where(l => l.RecordId == recordId).Select(l => l.SubmissionId).Distinct().ToListAsync(cancellationToken);
        var claims = await db.Set<RequestClaimEntity>().AsNoTracking().Where(c => c.RecordId == recordId).ToListAsync(cancellationToken);
        var kinds = editing.ToDictionary(id => id, _ => ArchivalClosingKinds.Edit);
        foreach (var claim in claims)
        {
            kinds.TryAdd(claim.SubmissionId, claim.Kind == RequestClaimKinds.Archival ? ArchivalClosingKinds.ArchivalRequest : ArchivalClosingKinds.ReassignmentRequest);
        }
        var ids = kinds.Keys.ToArray();
        var submissions = await db.Set<SubmissionEntity>().AsNoTracking()
            .Where(s => ids.Contains(s.Id) && s.Status == SubmissionStatuses.Pending).ToListAsync(cancellationToken);
        var authorIds = submissions.Select(s => s.AuthorId).Distinct().ToArray();
        var names = await db.Set<MemberEntity>().AsNoTracking().Where(m => authorIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Status == MemberStatus.Deleted ? MemberStatus.DeletedUserName : m.Username, cancellationToken);
        var closing = submissions.OrderBy(s => s.SubmittedAt).ThenBy(s => s.Id)
            .Select(s => new ArchivalClosingSubmission(s.Id, kinds[s.Id], new MemberRef(names.GetValueOrDefault(s.AuthorId, SubmissionViews.DeletedUser)), s.SubmittedAt))
            .ToList();

        var reserved = new List<ArchivalReservedHash>();
        if (type == RecordType.Video)
        {
            var live = await db.Set<HashAssociationEntity>().AsNoTracking()
                .Where(a => a.VideoId == recordId && a.State == AssociationStates.Live).OrderBy(a => a.Id).ToListAsync(cancellationToken);
            var counts = await queries.ConfirmationCountsAsync([.. live.Select(a => a.Id)], cancellationToken);
            var labels = await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => v.VideoId == recordId)
                .ToDictionaryAsync(v => v.Id, v => v.Label, StringComparer.Ordinal, cancellationToken);
            reserved.AddRange(live.Select(a => new ArchivalReservedHash(a.VersionId, a.Hash, labels.GetValueOrDefault(a.VersionId), counts.GetValueOrDefault(a.Id))));
        }

        var days = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArchiveRetentionDays);
        return new ArchivalPreview(record.Id, record.Type, title, blockingCount > 0, blockingCount, blocking, closing.Count, closing, reserved,
            days, ArchiveRetention.DeadlineFor(clock.GetUtcNow(), days));
    }
}
