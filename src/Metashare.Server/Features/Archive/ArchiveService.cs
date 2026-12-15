using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Archive;

/// <summary>How a record entered the archive. The cause of the most recent archival decides what reactivation requires.</summary>
public static class ArchiveCauses
{
    /// <summary>A Moderator or Administrator archived the record directly or approved an archival request.</summary>
    public const string Manual = "manual";

    /// <summary>Removing, reassigning, or blocking the last valid OSHash of a published video archived it.</summary>
    public const string LastVersionLost = "last_version_lost";

    public static bool IsKnown(string? cause) => cause is Manual or LastVersionLost;
}

/// <summary>How an archival ended.</summary>
public static class ArchivalEndKinds
{
    /// <summary>A reactivation republished the record under its original ID.</summary>
    public const string Reactivated = "reactivated";

    /// <summary>Archive retention deleted the record permanently.</summary>
    public const string Deleted = "deleted";
}

/// <summary>One archival of a record. The row with <see cref="EndedAt"/> null is the current archival.</summary>
public sealed class RecordArchivalEntity
{
    public long Id { get; set; }

    public string RecordId { get; set; } = "";

    public string Cause { get; set; } = ArchiveCauses.Manual;

    public string Reason { get; set; } = "";

    public Guid? ArchivedBy { get; set; }

    public DateTimeOffset ArchivedAt { get; set; }

    /// <summary>The submission whose approval caused the archival, when there is one. It completes as approved.</summary>
    public Guid? SubmissionId { get; set; }

    /// <summary>When cleanup may delete the record, fixed at archival; null keeps it without limit.</summary>
    public DateTimeOffset? RetainUntil { get; set; }

    /// <summary>Set by reactivation or permanent deletion.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    public Guid? EndedBy { get; set; }

    /// <summary><see cref="ArchivalEndKinds.Reactivated"/> or <see cref="ArchivalEndKinds.Deleted"/>.</summary>
    public string? EndKind { get; set; }

    /// <summary>The written reason of a direct reactivation.</summary>
    public string? EndReason { get; set; }

    /// <summary>The reactivation request whose approval ended the archival.</summary>
    public Guid? EndedSubmissionId { get; set; }
}

internal sealed class RecordArchivalEntityConfiguration : IEntityTypeConfiguration<RecordArchivalEntity>
{
    public void Configure(EntityTypeBuilder<RecordArchivalEntity> builder)
    {
        builder.ToTable("record_archivals");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).UseIdentityAlwaysColumn();
    }
}

/// <summary>
/// What to archive and why. <paramref name="ActingMemberId"/> is the Moderator or Administrator whose decision archives
/// the record. <paramref name="CausingSubmissionId"/> names a submission whose approval causes the archival; it is not
/// closed, because it completes as approved.
/// </summary>
public sealed record ArchivalRequest(string RecordId, string Cause, string Reason, Guid ActingMemberId, Guid? CausingSubmissionId = null);

/// <summary>The archival that was stored, the open submissions it closed, and the retention deadline.</summary>
public sealed record ArchivalResult(string RecordId, string Cause, DateTimeOffset ArchivedAt, IReadOnlyList<Guid> ClosedSubmissionIds, DateTimeOffset? RetainUntil = null);

/// <summary>The current archival of a record.</summary>
public sealed record ArchivalInfo(
    string RecordId, string Cause, string Reason, Guid? ArchivedBy, DateTimeOffset ArchivedAt, Guid? SubmissionId, DateTimeOffset? RetainUntil = null, long Id = 0);

/// <summary>
/// The archival primitive (decision records 0016 and 0019). One transactional operation sets a published record to
/// <c>archived</c> with a reason, a cause, the acting member, a timestamp, and the retention deadline, and stores the
/// archival in <c>record_archivals</c>. In the same transaction it closes every other open submission that edits the
/// record (it holds the record's lock), which releases all of that submission's locks and claims and cancels its
/// timers through <see cref="SubmissionCloser"/>, closes a now redundant archival request and reassignment requests
/// that target the record, flags open submissions that link to the record, and notifies the authors. A person,
/// studio, category, genre, tag, or source that a published record links to cannot be archived manually. The record's
/// OSHash associations stay live, so their hashes stay reserved with their confirmations and reports, while every
/// published read only returns published records, which makes the record and its hashes invisible.
/// <para>
/// Lock order: the caller's member row, then the open submissions holding locks on the records, then the record rows.
/// Callers that evaluate state before archiving call <see cref="LockForArchivalAsync"/> before they lock or read the
/// record rows, then <see cref="ArchiveLockedAsync"/>. <see cref="ArchiveAsync"/> does both. Requests that hold no
/// record lock (archival and reassignment requests) are closed with <c>SKIP LOCKED</c>; a request that a concurrent
/// decision holds is found obsolete by that decision.
/// </para>
/// </summary>
public sealed class ArchiveService(
    MetashareDbContext db,
    TimeProvider clock,
    SubmissionCloser closer,
    INotifier notifier,
    ShareSettingsStore settings,
    ScheduledActionScheduler scheduler,
    RequestClaims claims,
    OpenSubmissionRecheck recheck)
{
    public const string AlreadyArchived = "record_already_archived";
    public const string RecordReferenced = "record_referenced";
    public const string NotArchived = "record_not_archived";

    /// <summary>The scheduled action that deletes an archived record when its retention deadline passes.</summary>
    public const string RetentionDeletionKind = "archive.retention_deletion";

    /// <summary>Among overdue actions, retention deletion ranks with the other deletions.</summary>
    public const short RetentionDeletionPriority = 5;

    /// <summary>
    /// Locks, in this order, the open submissions that hold locks on the records and then the record rows (both in ID
    /// order). Requires the caller's transaction.
    /// </summary>
    public async Task LockForArchivalAsync(IReadOnlyCollection<string> recordIds, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var ids = recordIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return;
        }
        var holders = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => ids.Contains(l.RecordId)).Select(l => l.SubmissionId).Distinct().ToListAsync(cancellationToken);
        if (holders.Count > 0)
        {
            var ordered = holders.Order().ToArray();
            await db.Database.ExecuteSqlAsync($"SELECT id FROM submissions WHERE id = ANY({ordered}) ORDER BY id FOR UPDATE", cancellationToken);
        }
        await db.Database.ExecuteSqlAsync($"SELECT id FROM records WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", cancellationToken);
    }

    /// <summary>
    /// Archives a published record whose row the caller has locked. Requires the caller's transaction. Throws
    /// <c>record_not_found</c> for a record that is not published, <see cref="AlreadyArchived"/> when a competing
    /// archival won (the unique index on the open archival decides), and <see cref="RecordReferenced"/> when a
    /// published record links to a non-video record that is archived manually.
    /// </summary>
    public async Task<ArchivalResult> ArchiveLockedAsync(ArchivalRequest request, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (!ArchiveCauses.IsKnown(request.Cause))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Cause, "Use a known archival cause.");
        }
        var reason = request.Reason.Trim();
        if (reason.Length == 0 || AccountRules.CountCharacters(reason) > CatalogLimits.ReasonMaxLength)
        {
            throw MetashareException.Validation([new FieldError("reason", "required", "Explain why the record is archived, in at most 2,000 characters.")]);
        }
        var record = await db.Set<RecordEntity>().SingleOrDefaultAsync(r => r.Id == request.RecordId, cancellationToken);
        if (record is null || record.State != RecordStates.Published)
        {
            throw record?.State == RecordStates.Archived ? AlreadyArchivedError() : CatalogReadService.RecordNotFound();
        }
        if (record.Type != RecordType.Video.ToWire())
        {
            // Publication locks the records it links to FOR SHARE, so no new published link can appear while this
            // transaction holds the record row.
            var referrers = await PublishedReferrersAsync(db, record.Id, cancellationToken);
            if (referrers.Count > 0)
            {
                throw ReferencedError(referrers);
            }
        }

        var now = clock.GetUtcNow();
        var retentionDays = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.ArchiveRetentionDays);
        var archival = new RecordArchivalEntity
        {
            RecordId = record.Id,
            Cause = request.Cause,
            Reason = reason,
            ArchivedBy = request.ActingMemberId,
            ArchivedAt = now,
            SubmissionId = request.CausingSubmissionId,
            RetainUntil = ArchiveRetention.DeadlineFor(now, retentionDays),
        };
        record.State = RecordStates.Archived;
        record.UpdatedAt = now;
        db.Add(archival);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "record_archivals_current_key"))
        {
            throw AlreadyArchivedError();
        }
        if (archival.RetainUntil is { } deadline)
        {
            // The subject revision is the archival, so a deadline of an earlier archival can never delete the record.
            await scheduler.ScheduleAsync(RetentionDeletionKind, record.Id, archival.Id, deadline, RetentionDeletionPriority, cancellationToken: cancellationToken);
        }

        // Archiving closes every other open edit of the record in the same transaction and publishes none of it.
        var holders = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => l.RecordId == record.Id && l.SubmissionId != request.CausingSubmissionId)
            .Select(l => l.SubmissionId).Distinct().ToListAsync(cancellationToken);
        var closed = new List<Guid>();
        foreach (var submissionId in holders.Order())
        {
            var author = await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Id == submissionId)
                .Select(s => new { s.AuthorId, s.CurrentRevision }).SingleAsync(cancellationToken);
            if (await closer.CloseAsync(submissionId, SubmissionStatuses.Closed, CloseReasons.Archival, null, null, cancellationToken))
            {
                closed.Add(submissionId);
                notifier.Notify(author.AuthorId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(submissionId),
                    new { revision = author.CurrentRevision, reason = CloseReasons.Archival, recordId = record.Id });
            }
        }
        // A redundant archival request and reassignment requests that target the record close as well.
        closed.AddRange(await claims.CloseForRecordAsync(record.Id, request.CausingSubmissionId, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        // Open submissions that link to the record no longer pass: they are flagged for a reviewer.
        await recheck.AfterArchivalAsync(record.Id, request.CausingSubmissionId, cancellationToken);
        return new ArchivalResult(record.Id, request.Cause, now, closed, archival.RetainUntil);
    }

    /// <summary>Locks and archives one record in the caller's transaction.</summary>
    public async Task<ArchivalResult> ArchiveAsync(ArchivalRequest request, CancellationToken cancellationToken)
    {
        await LockForArchivalAsync([request.RecordId], cancellationToken);
        return await ArchiveLockedAsync(request, cancellationToken);
    }

    /// <summary>
    /// Ends the current archival of a record whose row the caller has locked: a reactivation or a permanent deletion.
    /// Cancels the retention deadline. A reactivated video's reserved OSHashes become its live matches again, so open
    /// requests to reassign them are obsolete and close.
    /// </summary>
    public async Task<RecordArchivalEntity> EndCurrentAsync(
        string recordId, string endKind, Guid? endedBy, string? reason, Guid? submissionId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var archival = await db.Set<RecordArchivalEntity>()
            .FromSql($"SELECT * FROM record_archivals WHERE record_id = {recordId} AND ended_at IS NULL FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new MetashareException(ErrorKind.Conflict, NotArchived, "This record is not archived.");
        archival.EndedAt = clock.GetUtcNow();
        archival.EndedBy = endedBy;
        archival.EndKind = endKind;
        archival.EndReason = reason;
        archival.EndedSubmissionId = submissionId;
        await db.SaveChangesAsync(cancellationToken);
        await scheduler.CancelAsync(RetentionDeletionKind, recordId, cancellationToken);
        if (endKind == ArchivalEndKinds.Reactivated)
        {
            var hashes = await db.Set<HashAssociationEntity>().AsNoTracking()
                .Where(a => a.VideoId == recordId && a.State == AssociationStates.Live).Select(a => a.Hash).ToListAsync(cancellationToken);
            await claims.CloseForHashesAsync(hashes, submissionId, cancellationToken);
        }
        return archival;
    }

    /// <summary>The current archival of a record, or null when the record is not archived.</summary>
    public async Task<ArchivalInfo?> CurrentAsync(string recordId, CancellationToken cancellationToken)
    {
        var row = await db.Set<RecordArchivalEntity>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.RecordId == recordId && a.EndedAt == null, cancellationToken);
        return row is null ? null : new ArchivalInfo(row.RecordId, row.Cause, row.Reason, row.ArchivedBy, row.ArchivedAt, row.SubmissionId, row.RetainUntil, row.Id);
    }

    /// <summary>Published records that link to the record, at most 50, in ID order.</summary>
    public static async Task<IReadOnlyList<string>> PublishedReferrersAsync(MetashareDbContext db, string recordId, CancellationToken cancellationToken) =>
        await db.QueryAsync("""
            SELECT DISTINCT l.record_id
            FROM record_links l JOIN records r ON r.id = l.record_id
            WHERE l.target_id = @id AND r.state = 'published'
            ORDER BY l.record_id
            LIMIT 50
            """, r => r.GetString(0), cancellationToken, RawSql.Param("id", recordId));

    public static MetashareException AlreadyArchivedError() =>
        new(ErrorKind.Conflict, AlreadyArchived, "This record is already archived.");

    public static MetashareException ReferencedError(IReadOnlyList<string> referrers) =>
        new(ErrorKind.Conflict, RecordReferenced,
            "Published records still link to this record. Change or archive them first; links from archived records do not count.")
        {
            Details = new Dictionary<string, object?> { ["recordIds"] = referrers },
        };

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Archival must run inside the caller's transaction.");
        }
    }
}
