using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// The review policy's side of account changes, called by the membership feature inside its transaction after it
/// stored the change (the member row is locked, so a concurrent automatic approval either finished first or sees the
/// new state). A suspension closes the open submissions or keeps them for manual review; neither lets a scheduled
/// approval publish. Demotion to Reader closes the member's open catalog submissions with a notice; hash reports are
/// a later milestone. Promotion never publishes queued work: timers only lose eligibility under a stricter role
/// policy. A deletion request closes open submissions; final deletion removes private drafts and unsuccessful
/// submissions, detaches the member from comments, and clears them as a preferred reviewer, while published work and
/// its history stay. The member's notifications are removed by the notification feature.
/// </summary>
public sealed class ReviewLifecycleHandler(
    MetashareDbContext db,
    SubmissionCloser closer,
    ReviewPolicyService policy,
    UnpublishedImageUsage images,
    INotifier notifier) : IMemberLifecycleHandler
{
    public async Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy suspensionPolicy, CancellationToken cancellationToken)
    {
        if (suspensionPolicy == SuspensionWorkPolicy.CloseOpenSubmissions)
        {
            await CloseOpenAsync(memberId, CloseReasons.Suspension, cancellationToken);
            return;
        }
        foreach (var submission in await LockOpenAsync(memberId, cancellationToken))
        {
            // Keep for manual review: locks and correction deadlines stay; automatic approval never returns.
            submission.ManualReviewRequirement ??= ReviewReasons.AuthorSuspended;
            if (submission.Phase == SubmissionPhases.AwaitingReview)
            {
                await policy.CancelApprovalAsync(submission, submission.ManualReviewRequirement, cancellationToken);
            }
            else
            {
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }

    public async Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken)
    {
        if (!RolePermissions.Has(newRole, Permission.ContributeChanges))
        {
            // Demotion to Reader. Hash reports are not submissions: they stay open and are still decided (decision 0016).
            await CloseOpenAsync(memberId, CloseReasons.Demotion, cancellationToken);
            return;
        }
        // Any other change, including a promotion, publishes nothing; a timer that the new role rules out stops now.
        var settings = await policy.ReadSettingsAsync(cancellationToken);
        await policy.CancelIneligibleTimersAsync(settings, memberId, cancellationToken);
    }

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) =>
        CloseOpenAsync(memberId, CloseReasons.Deletion, cancellationToken);

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await CloseOpenAsync(memberId, CloseReasons.Deletion, cancellationToken, notify: false);
        var drafts = await db.Set<DraftEntity>().AsNoTracking().Where(d => d.AuthorId == memberId).Select(d => d.Id).ToListAsync(cancellationToken);
        foreach (var draftId in drafts)
        {
            await images.ReleaseAsync(memberId, "draft", draftId, cancellationToken);
        }
        await db.Set<DraftEntity>().Where(d => d.AuthorId == memberId).ExecuteDeleteAsync(cancellationToken);
        var unsuccessful = await db.Set<SubmissionEntity>()
            .Where(s => s.AuthorId == memberId && (s.Status == SubmissionStatuses.Rejected || s.Status == SubmissionStatuses.Withdrawn || s.Status == SubmissionStatuses.Closed))
            .ToListAsync(cancellationToken);
        foreach (var submission in unsuccessful)
        {
            await SubmissionRemoval.DeleteAsync(db, images, submission, cancellationToken);
        }
        // Retained moderation records keep no identifying reference: comments become those of "Deleted User".
        await db.Set<SubmissionCommentEntity>().Where(c => c.AuthorId == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.AuthorId, (Guid?)null), cancellationToken);
        // A deleted reviewer can no longer be the preferred reviewer of anyone's resubmission.
        await db.Set<SubmissionEntity>().Where(s => s.PreferredReviewerId == memberId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.PreferredReviewerId, (Guid?)null), cancellationToken);
        await db.Set<ReviewPresenceEntity>().Where(p => p.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<ReviewQueuePreferencesEntity>().Where(p => p.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }

    private async Task CloseOpenAsync(Guid memberId, string reason, CancellationToken cancellationToken, bool notify = true)
    {
        foreach (var submission in await LockOpenAsync(memberId, cancellationToken))
        {
            if (await closer.CloseAsync(submission.Id, SubmissionStatuses.Closed, reason, null, null, cancellationToken) && notify)
            {
                notifier.Notify(memberId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
                    new { revision = submission.CurrentRevision, reason });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private Task<List<SubmissionEntity>> LockOpenAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Set<SubmissionEntity>()
            .FromSql($"SELECT * FROM submissions WHERE author_id = {memberId} AND status = 'pending' ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
}

/// <summary>
/// Applies settings changes to running timers at once: switching automatic approval off cancels every pending timer,
/// withdrawing the permission for potential duplicates or turning off direct publication for trusted roles cancels
/// the timers the stricter policy rules out. A longer or shorter delay applies to future submissions and revisions
/// only, and switching automatic approval on again never restarts a cancelled timer.
/// </summary>
public sealed class ReviewSettingsChangeHandler(ReviewPolicyService policy) : IShareSettingsChangeHandler
{
    private static readonly string[] PolicyKeys =
    [
        ShareSettings.AutomaticApprovalEnabled.Key,
        ShareSettings.AutomaticApprovalWithDuplicates.Key,
        ShareSettings.DirectPublicationForTrustedRoles.Key,
    ];

    public async Task OnChangedAsync(ShareSettingsSnapshot before, ShareSettingsSnapshot after, IReadOnlyCollection<string> changedKeys, CancellationToken cancellationToken)
    {
        if (PolicyKeys.Any(changedKeys.Contains))
        {
            await policy.CancelIneligibleTimersAsync(after, null, cancellationToken);
        }
    }
}
