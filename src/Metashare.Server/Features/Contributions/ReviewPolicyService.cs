using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// Applies the pure <see cref="ReviewPolicy"/> to stored submissions: reads the settings it needs inside the caller's
/// transaction, checks the author's current restrictions, sets or cancels the automatic approval timer, and resolves
/// the eligible reviewers from current roles. Every caller runs inside a write transaction that already holds the
/// submission row.
/// </summary>
public sealed class ReviewPolicyService(
    MetashareDbContext db,
    TimeProvider clock,
    SubmissionTimers timers,
    IEnumerable<IMemberWriteCheck> writeChecks,
    MemberAccessGate accessGate,
    INotifier notifier)
{
    /// <summary>The settings of the review policy and limits, read with <c>FOR SHARE</c>.</summary>
    public static readonly ShareSetting[] Settings =
    [
        ShareSettings.DirectPublicationForTrustedRoles,
        ShareSettings.MaxOpenSubmissions,
        ShareSettings.AutomaticApprovalEnabled,
        ShareSettings.AutomaticApprovalHours,
        ShareSettings.AutomaticApprovalWithDuplicates,
        ShareSettings.CorrectionReminderHours,
        ShareSettings.CorrectionCloseHours,

        // The profile and the share requirements the proposal is validated against: a profile change, which locks every
        // setting FOR UPDATE in key order, either commits before this write and is seen, or waits for it.
        ShareSettings.ActiveProfileId,
        ShareSettings.CatalogRequirements,
    ];

    public Task<ShareSettingsSnapshot> ReadSettingsAsync(CancellationToken cancellationToken) =>
        LockedSettings.ReadAsync(db, Settings, cancellationToken);

    /// <summary>The policy input of a new proposal by <paramref name="authorRole"/>.</summary>
    public static ReviewPolicyInput NewProposalInput(
        Role authorRole, ShareSettingsSnapshot settings, bool reusesWork, bool hasDuplicates = false, IReadOnlyCollection<string>? actionKinds = null) => new(
        ReviewSubject.NewProposal,
        authorRole,
        settings.Get(ShareSettings.DirectPublicationForTrustedRoles),
        settings.Get(ShareSettings.AutomaticApprovalEnabled),
        settings.Get(ShareSettings.AutomaticApprovalHours),
        HasPotentialDuplicates: hasDuplicates,
        AllowAutomaticApprovalWithDuplicates: settings.Get(ShareSettings.AutomaticApprovalWithDuplicates),
        StickyRequirement: reusesWork ? ReviewReasons.ResubmittedWork : null,
        ActionKinds: actionKinds ?? [ReviewActionKinds.CatalogEdit]);

    /// <summary>The policy input of a queued submission under the current settings and author state.</summary>
    public static ReviewPolicyInput QueuedInput(
        SubmissionEntity submission, Role authorRole, ShareSettingsSnapshot settings, bool authorRestricted, bool hasDuplicates, bool hasConflicts = false,
        IReadOnlyCollection<string>? actionKinds = null) => new(
        ReviewSubject.QueuedWork,
        authorRole,
        settings.Get(ShareSettings.DirectPublicationForTrustedRoles),
        settings.Get(ShareSettings.AutomaticApprovalEnabled),
        settings.Get(ShareSettings.AutomaticApprovalHours),
        HasPotentialDuplicates: hasDuplicates,
        AllowAutomaticApprovalWithDuplicates: settings.Get(ShareSettings.AutomaticApprovalWithDuplicates),
        ChangesRequested: submission.ChangesRequestedCount > 0,
        StickyRequirement: submission.ManualReviewRequirement,
        HasUnresolvedConflicts: hasConflicts,
        AuthorRestricted: authorRestricted,
        ActionKinds: actionKinds ?? [ReviewActionKinds.CatalogEdit]);

    /// <summary>
    /// Whether any write check or access restriction currently blocks the member, including an inactive account.
    /// A restricted author's work never publishes automatically.
    /// </summary>
    public async Task<bool> IsRestrictedAsync(MemberEntity member, CancellationToken cancellationToken)
    {
        if (member.Status != MemberStatus.Active || !RolePermissions.Has(member.Role, Permission.ContributeChanges))
        {
            return true;
        }
        var now = clock.GetUtcNow();
        foreach (var check in writeChecks)
        {
            if (await check.CheckAsync(member, now, cancellationToken) is not null)
            {
                return true;
            }
        }
        return await accessGate.EvaluateAsync(new MemberAccessContext(member, AccessChannel.Web, now), cancellationToken) is not null;
    }

    /// <summary>
    /// Applies the route of a freshly accepted submission or revision: starts the full waiting period from now for a
    /// timed approval, otherwise records the reason for manual review. Any timer of an earlier revision is cancelled.
    /// </summary>
    public async Task ApplyAcceptedRouteAsync(SubmissionEntity submission, ReviewRoute route, CancellationToken cancellationToken)
    {
        await timers.CancelApprovalAsync(submission.Id, cancellationToken);
        if (route.Kind == ReviewRouteKind.TimedApproval)
        {
            submission.AutoApproveAt = clock.GetUtcNow() + route.WaitingPeriod!.Value;
            submission.ReviewReason = ReviewReasons.AutomaticApproval;
            await db.SaveChangesAsync(cancellationToken);
            await timers.ScheduleApprovalAsync(submission, cancellationToken);
        }
        else
        {
            submission.AutoApproveAt = null;
            submission.ReviewReason = route.Reason;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Cancels a running automatic approval and records why the submission now needs a manual decision.</summary>
    public async Task CancelApprovalAsync(SubmissionEntity submission, string reason, CancellationToken cancellationToken)
    {
        submission.AutoApproveAt = null;
        submission.ReviewReason = reason;
        submission.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await timers.CancelApprovalAsync(submission.Id, cancellationToken);
    }

    /// <summary>
    /// Rechecks the timers of the given open submissions under the current settings and their authors' current roles,
    /// and cancels each one a stricter policy rules out. Rows other transactions hold are skipped: those transactions
    /// recheck the policy themselves, and the approval handler always does before publishing.
    /// </summary>
    public async Task<int> CancelIneligibleTimersAsync(ShareSettingsSnapshot settings, Guid? authorId, CancellationToken cancellationToken)
    {
        var candidates = authorId is { } author
            ? await db.Set<SubmissionEntity>()
                .FromSql($"SELECT * FROM submissions WHERE auto_approve_at IS NOT NULL AND author_id = {author} ORDER BY id FOR UPDATE SKIP LOCKED")
                .ToListAsync(cancellationToken)
            : await db.Set<SubmissionEntity>()
                .FromSql($"SELECT * FROM submissions WHERE auto_approve_at IS NOT NULL ORDER BY id FOR UPDATE SKIP LOCKED")
                .ToListAsync(cancellationToken);
        if (candidates.Count == 0)
        {
            return 0;
        }
        var authorIds = candidates.Select(s => s.AuthorId).Distinct().ToArray();
        var roles = await db.Set<MemberEntity>().AsNoTracking().Where(m => authorIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Role, cancellationToken);
        var cancelled = 0;
        foreach (var submission in candidates)
        {
            var role = roles.GetValueOrDefault(submission.AuthorId, Role.Reader);
            var route = ReviewPolicy.Decide(QueuedInput(submission, role, settings, authorRestricted: false, submission.HasPotentialDuplicates));
            if (route.Kind != ReviewRouteKind.TimedApproval)
            {
                await CancelApprovalAsync(submission, route.Reason, cancellationToken);
                cancelled++;
            }
        }
        return cancelled;
    }

    /// <summary>Active, unsuspended Moderators and Administrators, resolved now, except the given member.</summary>
    public async Task<IReadOnlyList<Guid>> EligibleReviewersAsync(Guid? except, CancellationToken cancellationToken)
    {
        var roles = new[] { Role.Moderator, Role.Administrator };
        var now = clock.GetUtcNow();
        var members = await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Status == MemberStatus.Active && roles.Contains(m.Role)
                && (m.SuspendedAt == null || (m.SuspendedUntil != null && m.SuspendedUntil <= now)))
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);
        return [.. members.Where(id => id != except).Order()];
    }

    /// <summary>Active Administrators, for warnings about submissions nobody can decide.</summary>
    public async Task<IReadOnlyList<Guid>> AdministratorsAsync(CancellationToken cancellationToken) =>
        await db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Status == MemberStatus.Active && m.Role == Role.Administrator)
            .Select(m => m.Id).ToListAsync(cancellationToken);

    /// <summary>
    /// Tells the eligible reviewers about a submission that awaits review. For a resubmission after Request Changes,
    /// the preferred reviewer, if still eligible, gets the personal notice in place of the general one.
    /// </summary>
    public async Task NotifyReviewersAsync(SubmissionEntity submission, bool revised, CancellationToken cancellationToken)
    {
        var reviewers = await EligibleReviewersAsync(submission.AuthorId, cancellationToken);
        var data = new { revision = submission.CurrentRevision, potentialDuplicates = submission.HasPotentialDuplicates, reason = submission.ReviewReason };
        var subject = SubmissionTimers.Subject(submission.Id);
        foreach (var reviewer in reviewers)
        {
            var kind = !revised
                ? NotificationKinds.ReviewSubmitted
                : reviewer == submission.PreferredReviewerId ? NotificationKinds.ReviewResubmittedToYou : NotificationKinds.ReviewRevised;
            notifier.Notify(reviewer, kind, NotificationSubjects.Review, subject, data);
        }
    }
}
