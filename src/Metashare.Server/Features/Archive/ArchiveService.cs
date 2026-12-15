using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Hosting;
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

    /// <summary>Set by reactivation (a later feature).</summary>
    public DateTimeOffset? EndedAt { get; set; }

    public Guid? EndedBy { get; set; }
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

/// <summary>The archival that was stored and the open submissions it closed.</summary>
public sealed record ArchivalResult(string RecordId, string Cause, DateTimeOffset ArchivedAt, IReadOnlyList<Guid> ClosedSubmissionIds);

/// <summary>The current archival of a record.</summary>
public sealed record ArchivalInfo(string RecordId, string Cause, string Reason, Guid? ArchivedBy, DateTimeOffset ArchivedAt, Guid? SubmissionId);

/// <summary>
/// The archival primitive (decision record 0016). One transactional operation sets a published record to
/// <c>archived</c> with a reason, a cause, the acting member, and a timestamp, and stores the archival in
/// <c>record_archivals</c>. In the same transaction it closes every other open submission that edits the record (it
/// holds the record's lock), which releases all of that submission's locks and claims and cancels its timers through
/// <see cref="SubmissionCloser"/>, and notifies its author. The record's OSHash associations stay live, so their
/// hashes stay reserved with their confirmations and reports, while every published read (browse, search, record
/// pages, home totals, Metadata Source API catalog, search, and lookups) only returns published records, which makes
/// the record and its hashes invisible. Archival requests, incoming reference checks, reactivation, retention, and
/// direct Administrator actions build on this service later.
/// <para>
/// Lock order: the caller's member row, then the open submissions holding locks on the records, then the record rows.
/// Callers that evaluate state before archiving call <see cref="LockForArchivalAsync"/> before they lock or read the
/// record rows, then <see cref="ArchiveLockedAsync"/>. <see cref="ArchiveAsync"/> does both.
/// </para>
/// </summary>
public sealed class ArchiveService(MetashareDbContext db, TimeProvider clock, SubmissionCloser closer, INotifier notifier)
{
    public const string AlreadyArchived = "record_already_archived";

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
    /// <c>record_not_found</c> for a record that is not published and <see cref="AlreadyArchived"/> when a competing
    /// archival won (the unique index on the open archival decides).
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
            throw record?.State == RecordStates.Archived
                ? new MetashareException(ErrorKind.Conflict, AlreadyArchived, "This record is already archived.")
                : CatalogReadService.RecordNotFound();
        }

        var now = clock.GetUtcNow();
        record.State = RecordStates.Archived;
        record.UpdatedAt = now;
        db.Add(new RecordArchivalEntity
        {
            RecordId = record.Id,
            Cause = request.Cause,
            Reason = reason,
            ArchivedBy = request.ActingMemberId,
            ArchivedAt = now,
            SubmissionId = request.CausingSubmissionId,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "record_archivals_current_key"))
        {
            throw new MetashareException(ErrorKind.Conflict, AlreadyArchived, "This record is already archived.");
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
        await db.SaveChangesAsync(cancellationToken);
        return new ArchivalResult(record.Id, request.Cause, now, closed);
    }

    /// <summary>Locks and archives one record in the caller's transaction.</summary>
    public async Task<ArchivalResult> ArchiveAsync(ArchivalRequest request, CancellationToken cancellationToken)
    {
        await LockForArchivalAsync([request.RecordId], cancellationToken);
        return await ArchiveLockedAsync(request, cancellationToken);
    }

    /// <summary>The current archival of a record, or null when the record is not archived.</summary>
    public async Task<ArchivalInfo?> CurrentAsync(string recordId, CancellationToken cancellationToken)
    {
        var row = await db.Set<RecordArchivalEntity>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.RecordId == recordId && a.EndedAt == null, cancellationToken);
        return row is null ? null : new ArchivalInfo(row.RecordId, row.Cause, row.Reason, row.ArchivedBy, row.ArchivedAt, row.SubmissionId);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Archival must run inside the caller's transaction.");
        }
    }
}

/// <summary>Registers the archival primitive. It has no endpoints of its own yet.</summary>
public sealed class ArchiveModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) => services.AddScoped<ArchiveService>();

    public void MapEndpoints(MetashareRoutes routes)
    {
    }
}
