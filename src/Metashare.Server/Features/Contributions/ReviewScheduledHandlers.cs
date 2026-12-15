using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// Publishes a submission when its automatic approval is due. Inside the runner's transaction it reads the settings,
/// locks the author's member row and the submission row in the usual order, and rechecks everything before
/// publishing: the revision and the stored deadline (so a cancelled or replaced timer never publishes), eligibility
/// under the current policy, the author's role, account state, and every write check and access restriction,
/// validation, duplicates, and conflicts. A restricted author's work waits and is rechecked later; a stricter policy
/// cancels the timer; a conflict flags the submission for manual review. Publication uses the same path as a
/// reviewer's approval.
/// </summary>
public sealed class AutomaticApprovalHandler(
    TimeProvider clock,
    SubmissionCloser closer,
    ReviewPolicyService policy,
    ReviewService reviews,
    OpenSubmissionRecheck recheck,
    ILogger<AutomaticApprovalHandler> logger) : IScheduledActionHandler
{
    /// <summary>How often an approval whose author is restricted is checked again.</summary>
    public static readonly TimeSpan RestrictionRecheckInterval = TimeSpan.FromMinutes(15);

    public const string PublicationFailed = "publication_failed";

    public string Kind => SubmissionTimers.AutomaticApproval;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(action.SubjectId, out var id))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var now = clock.GetUtcNow();
        var settings = await policy.ReadSettingsAsync(cancellationToken);
        var authorId = await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Id == id).Select(s => (Guid?)s.AuthorId).SingleOrDefaultAsync(cancellationToken);
        if (authorId is null)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var author = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {authorId.Value} FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var submission = await closer.LockAsync(id, cancellationToken);
        if (author is null || submission is null || !IsCurrentTimer(submission, action, now))
        {
            return ScheduledActionOutcome.Obsolete;
        }

        var restricted = await policy.IsRestrictedAsync(author, cancellationToken);
        var route = ReviewPolicy.Decide(ReviewPolicyService.QueuedInput(submission, author.Role, settings, restricted, submission.HasPotentialDuplicates));
        if (ReviewReasons.IsTransient(route.Reason))
        {
            // The work never publishes while its author is restricted; once access returns, the next check rechecks everything.
            action.DueAt = now + RestrictionRecheckInterval;
            return ScheduledActionOutcome.Postponed;
        }
        if (route.Kind != ReviewRouteKind.TimedApproval)
        {
            await policy.CancelApprovalAsync(submission, route.Reason, cancellationToken);
            return ScheduledActionOutcome.Obsolete;
        }

        var issues = await recheck.FindIssuesAsync(submission, cancellationToken);
        if (issues.Count > 0)
        {
            await recheck.FlagAsync(submission, issues, cancellationToken);
            return ScheduledActionOutcome.Done;
        }
        if (submission.HasPotentialDuplicates && !settings.Get(Core.Settings.ShareSettings.AutomaticApprovalWithDuplicates))
        {
            await policy.CancelApprovalAsync(submission, ReviewReasons.PotentialDuplicates, cancellationToken);
            return ScheduledActionOutcome.Obsolete;
        }

        var transaction = db.Database.CurrentTransaction!;
        await transaction.CreateSavepointAsync("automatic_approval", cancellationToken);
        try
        {
            await reviews.ApproveLockedAsync(submission, RevisionKinds.Automatic, null, null, cancellationToken);
            return ScheduledActionOutcome.Done;
        }
        catch (MetashareException ex) when (ex.Kind is ErrorKind.Conflict or ErrorKind.Validation)
        {
            // A late conflict such as a document size limit: keep the catalog unchanged and leave the decision to a reviewer.
            logger.LogInformation("Automatic approval of submission {SubmissionId} stopped with {Code}", id, ex.Code);
            await transaction.RollbackToSavepointAsync("automatic_approval", cancellationToken);
            db.ChangeTracker.Clear();
            db.Attach(action);
            var reloaded = await closer.LockAsync(id, cancellationToken);
            if (reloaded is null)
            {
                return ScheduledActionOutcome.Obsolete;
            }
            var issue = ex.Code == ReviewService.ConsequenceChanged
                ? ReviewService.ConsequenceIssue((IReadOnlyList<string>)ex.Details!["archivedRecordIds"]!)
                : new ReviewIssue(ex.Code, ex.Message);
            await recheck.FlagAsync(reloaded, [issue], cancellationToken);
            return ScheduledActionOutcome.Done;
        }
    }

    private static bool IsCurrentTimer(SubmissionEntity submission, ScheduledActionEntity action, DateTimeOffset now) =>
        submission.Status == SubmissionStatuses.Pending
        && submission.Phase == SubmissionPhases.AwaitingReview
        && submission.CurrentRevision == action.SubjectRevision
        && submission.AutoApproveAt is { } due && due <= now;
}

/// <summary>Sends the one reminder of a request for changes with the remaining time, unless closure is already due.</summary>
public sealed class CorrectionReminderHandler(TimeProvider clock, SubmissionCloser closer, INotifier notifier, SubmissionEvents events) : IScheduledActionHandler
{
    public string Kind => SubmissionTimers.CorrectionReminder;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var submission = Guid.TryParse(action.SubjectId, out var id) ? await closer.LockAsync(id, cancellationToken) : null;
        if (submission is null || !CorrectionClosureHandler.AwaitsCorrections(submission, action) || submission.CorrectionCloseAt is not { } closeAt || closeAt <= now)
        {
            // Resubmitted, decided, or closure is due as well: the closure notice replaces the reminder.
            return ScheduledActionOutcome.Obsolete;
        }
        notifier.Notify(submission.AuthorId, NotificationKinds.CorrectionReminder, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { revision = submission.CurrentRevision, closeAt, remainingHours = Math.Max(0, (int)Math.Floor((closeAt - now).TotalHours)) });
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.CorrectionReminder, submission.CurrentRevision);
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>
/// Closes a submission whose corrections did not arrive in time: the whole submission, once, with its locks and
/// claims released and nothing published. Closing cancels the reminder if it is still pending.
/// </summary>
public sealed class CorrectionClosureHandler(SubmissionCloser closer, INotifier notifier) : IScheduledActionHandler
{
    public string Kind => SubmissionTimers.CorrectionClosure;

    public static bool AwaitsCorrections(SubmissionEntity submission, ScheduledActionEntity action) =>
        submission.Status == SubmissionStatuses.Pending
        && submission.Phase == SubmissionPhases.AwaitingCorrections
        && submission.ChangesRequestedCount == action.SubjectRevision;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var submission = Guid.TryParse(action.SubjectId, out var id) ? await closer.LockAsync(id, cancellationToken) : null;
        if (submission is null || !AwaitsCorrections(submission, action))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        await closer.CloseAsync(submission.Id, SubmissionStatuses.Closed, CloseReasons.CorrectionDeadline, null, null, cancellationToken);
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { revision = submission.CurrentRevision, reason = CloseReasons.CorrectionDeadline });
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>Reminds the author seven days before a draft is deleted, unless a content change replaced the timer.</summary>
public sealed class DraftRetentionReminderHandler(TimeProvider clock, INotifier notifier) : IScheduledActionHandler
{
    public string Kind => SubmissionTimers.DraftReminder;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var draft = Guid.TryParse(action.SubjectId, out var id)
            ? await db.Set<DraftEntity>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken)
            : null;
        if (draft is null || draft.Version != action.SubjectRevision || draft.ExpiresAt <= now)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        notifier.Notify(draft.AuthorId, NotificationKinds.DraftDeletionReminder, NotificationSubjects.Draft, SubmissionTimers.Subject(draft.Id),
            new { deleteAt = draft.ExpiresAt });
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>Deletes a draft 30 days after its last content change and releases its image references.</summary>
public sealed class DraftRetentionDeletionHandler(TimeProvider clock, UnpublishedImageUsage images) : IScheduledActionHandler
{
    public string Kind => SubmissionTimers.DraftDeletion;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (!Guid.TryParse(action.SubjectId, out var id))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var draft = await db.Set<DraftEntity>().FromSql($"SELECT * FROM drafts WHERE id = {id} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (draft is null || draft.Version != action.SubjectRevision || draft.ExpiresAt > now)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        await images.ReleaseAsync(draft.AuthorId, "draft", draft.Id, cancellationToken);
        await db.Set<DraftEntity>().Where(d => d.Id == id).ExecuteDeleteAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>Reminds the author seven days before an unsuccessful submission is deleted.</summary>
public sealed class SubmissionRetentionReminderHandler(TimeProvider clock, INotifier notifier) : IScheduledActionHandler
{
    public string Kind => SubmissionTimers.SubmissionReminder;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var submission = Guid.TryParse(action.SubjectId, out var id)
            ? await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            : null;
        if (submission?.RetainedUntil is not { } deleteAt || deleteAt <= now)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionDeletionReminder, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { deleteAt, status = submission.Status });
        await db.SaveChangesAsync(cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>
/// Deletes an unsuccessful submission at the end of its retention period with all revisions and feedback, releases
/// its image references, and removes notifications that link to it. Never touches a submission awaiting review or
/// corrections, or an approved one.
/// </summary>
public sealed class SubmissionRetentionDeletionHandler(TimeProvider clock, SubmissionCloser closer, UnpublishedImageUsage images, SubmissionEvents events) : IScheduledActionHandler
{
    public string Kind => SubmissionTimers.SubmissionDeletion;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var submission = Guid.TryParse(action.SubjectId, out var id) ? await closer.LockAsync(id, cancellationToken) : null;
        if (submission is null
            || submission.Status is not (SubmissionStatuses.Rejected or SubmissionStatuses.Withdrawn or SubmissionStatuses.Closed)
            || submission.RetainedUntil is not { } until || until > now)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        await SubmissionRemoval.DeleteAsync(db, images, submission, cancellationToken);
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.Deleted);
        return ScheduledActionOutcome.Done;
    }
}

/// <summary>The removal of an unsuccessful submission with everything that belongs to it.</summary>
public static class SubmissionRemoval
{
    public static async Task DeleteAsync(MetashareDbContext db, UnpublishedImageUsage images, SubmissionEntity submission, CancellationToken cancellationToken)
    {
        var subject = SubmissionTimers.Subject(submission.Id);
        await images.ReleaseAsync(submission.AuthorId, "submission", submission.Id, cancellationToken);
        await db.Set<NotificationEntity>()
            .Where(n => n.SubjectId == subject && (n.SubjectType == NotificationSubjects.Submission || n.SubjectType == NotificationSubjects.Review))
            .ExecuteDeleteAsync(cancellationToken);
        // Revisions, comments, names, locks, and presence rows go with the submission (ON DELETE CASCADE).
        await db.Set<SubmissionEntity>().Where(s => s.Id == submission.Id).ExecuteDeleteAsync(cancellationToken);
        db.Entry(submission).State = EntityState.Detached;
    }
}
