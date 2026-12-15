using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.HashModeration;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>
/// The seam to stored images for permanent deletion of an archived record (decision record 0019). Cleanup calls
/// <see cref="ReleaseAsync"/> once, inside its transaction, for each record it deletes. The image storage feature
/// implements it by releasing every image reference the record still holds (artwork of its document and of its
/// remaining revisions); a stored file is deleted only when no other reference remains, after the delay for stored
/// images. Until that feature registers its implementation, <see cref="NoArchivedRecordReferences"/> is used.
/// </summary>
public interface IArchivedRecordReferences
{
    /// <summary>Releases the image references of a permanently deleted record. Runs in the cleanup transaction and must be idempotent.</summary>
    Task ReleaseAsync(string recordId, CancellationToken cancellationToken);
}

/// <summary>The default while catalog records hold no stored images.</summary>
public sealed class NoArchivedRecordReferences : IArchivedRecordReferences
{
    public Task ReleaseAsync(string recordId, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Deletes an archived record when its retention deadline passes (case M3-11). The action is scheduled at archival
/// with the archival as its subject revision, so a deadline of an earlier archival never acts. Inside the runner's
/// transaction the handler locks the record row and rechecks: the archival must still be current and the record
/// archived, otherwise the action is obsolete (an approved reactivation also cancels it). An open reactivation request
/// (it holds the record's lock) or an open request to reassign one of the video's reserved hashes defers deletion:
/// the action is checked again later and the deadline stays unchanged. A deletion after downtime runs once, however
/// late. Two workers never run one action (<c>SKIP LOCKED</c> on the action row), and a second run finds the record
/// deleted.
/// <para>
/// Permanent deletion keeps the record row as a <c>deleted</c> tombstone so the ID is never reused, and removes its
/// document, remaining revisions, names, outgoing links, and external ID claims. Linked records stay intact. A video's reservations that
/// remain end as <c>released</c>, their confirmations are removed, and their open reports close as obsolete; the hashes
/// can be submitted again with zero confirmations. Hash blocks stay in effect, and matches already reassigned to other
/// videos keep their confirmations. Image references are released through <see cref="IArchivedRecordReferences"/>.
/// </para>
/// </summary>
public sealed class ArchiveRetentionHandler(
    TimeProvider clock,
    ArchiveService archive,
    HashGuard hashes,
    AssociationLifecycle associations,
    IArchivedRecordReferences images,
    AuditLog audit) : IScheduledActionHandler
{
    /// <summary>How often a deferred deletion is checked again.</summary>
    public static readonly TimeSpan DeferralRecheckInterval = TimeSpan.FromHours(1);

    /// <summary>How soon a record that another transaction holds is checked again.</summary>
    public static readonly TimeSpan BusyRecheckInterval = TimeSpan.FromMinutes(1);

    public const string ReleasedReason = "Archive retention deleted the archived video.";

    public string Kind => ArchiveService.RetentionDeletionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var recordId = action.SubjectId;
        // The record row next: a reactivation, a new request, or a competing cleanup serializes on it. The runner
        // already holds this action's row, and an approved reactivation holds the record row while it cancels this
        // action, so waiting here could deadlock. A busy record is checked again shortly instead.
        var record = await db.Set<RecordEntity>()
            .FromSql($"SELECT * FROM records WHERE id = {recordId} FOR UPDATE SKIP LOCKED")
            .SingleOrDefaultAsync(cancellationToken);
        if (record is null)
        {
            if (!await db.Set<RecordEntity>().AnyAsync(r => r.Id == recordId, cancellationToken))
            {
                return ScheduledActionOutcome.Obsolete;
            }
            action.DueAt = now + BusyRecheckInterval;
            return ScheduledActionOutcome.Postponed;
        }
        var archival = await db.Set<RecordArchivalEntity>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == action.SubjectRevision && a.RecordId == recordId, cancellationToken);
        if (archival is null || archival.EndedAt is not null || record.State != RecordStates.Archived)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        switch (ArchiveRetention.Due(archival.RetainUntil, now, await ArchiveQueries.HasDeferringRequestAsync(db, recordId, cancellationToken)))
        {
            case ArchiveCleanupStep.Keep:
                if (archival.RetainUntil is not { } deadline)
                {
                    return ScheduledActionOutcome.Obsolete;
                }
                action.DueAt = deadline;
                return ScheduledActionOutcome.Postponed;
            case ArchiveCleanupStep.Defer:
                action.DueAt = now + DeferralRecheckInterval;
                return ScheduledActionOutcome.Postponed;
            default:
                break;
        }

        // Remaining reservations end as released; their confirmations go with the deleted video.
        var live = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => a.VideoId == recordId && a.State == AssociationStates.Live).ToListAsync(cancellationToken);
        if (live.Count > 0)
        {
            await hashes.LockAsync(live.Select(a => a.Hash), cancellationToken);
            var ids = live.Select(a => a.Id).ToArray();
            var tracked = await db.Set<HashAssociationEntity>()
                .FromSql($"SELECT * FROM hash_associations WHERE id = ANY({ids}) AND state = 'live' ORDER BY id FOR UPDATE")
                .ToListAsync(cancellationToken);
            await associations.EndAsync(tracked, AssociationEndKinds.Released, null, ReleasedReason, cancellationToken);
        }
        var videoAssociations = db.Set<HashAssociationEntity>().Where(a => a.VideoId == recordId).Select(a => a.Id);
        await db.Set<HashConfirmationEntity>().Where(c => videoAssociations.Contains(c.AssociationId)).ExecuteDeleteAsync(cancellationToken);
        await db.Set<VideoVersionEntity>().Where(v => v.VideoId == recordId)
            .ExecuteUpdateAsync(u => u
                .SetProperty(v => v.Label, (string?)null)
                .SetProperty(v => v.FileSize, (long?)null)
                .SetProperty(v => v.Width, (int?)null)
                .SetProperty(v => v.Height, (int?)null)
                .SetProperty(v => v.DurationSeconds, (double?)null)
                .SetProperty(v => v.State, VersionStates.Removed), cancellationToken);

        // The metadata, remaining revisions, and links to other records go; the linked records stay.
        await db.Set<RecordRevisionEntity>().Where(r => r.RecordId == recordId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<RecordNameEntity>().Where(n => n.RecordId == recordId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<RecordLinkEntity>().Where(l => l.RecordId == recordId).ExecuteDeleteAsync(cancellationToken);
        // The external IDs the archived record still held are released, so other records can take them. Deleting by
        // record ID never touches a later claim of the same ID by another record or submission.
        var releasedIds = await db.Set<Profiles.ExternalIdClaimEntity>().Where(c => c.RecordId == recordId).ExecuteDeleteAsync(cancellationToken);
        await images.ReleaseAsync(recordId, cancellationToken);
        record.State = RecordStates.Deleted;
        record.Document = "{}";
        record.SortKey = "";
        record.PublishedOn = null;
        record.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await archive.EndCurrentAsync(recordId, ArchivalEndKinds.Deleted, null, null, null, cancellationToken);
        audit.Administration("archive.record_deleted", AuditActor.System, "record", recordId,
            details: new { type = record.Type, releasedReservations = live.Count, releasedExternalIds = releasedIds, archivedAt = archival.ArchivedAt, retainUntil = archival.RetainUntil });
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}
