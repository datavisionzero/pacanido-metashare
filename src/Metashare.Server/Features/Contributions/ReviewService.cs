using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

public sealed record DecisionResult(string Status, IReadOnlyDictionary<string, string>? RecordIds = null, string? Phase = null, string? ReviewReason = null);

/// <summary>
/// The decisions of the review policy. Moderators and Administrators decide the current revision of a submission as a
/// whole: approve, reject, request changes, require manual review, or close a submission awaiting corrections early.
/// Authors never decide their own submission, not even a sole Administrator. Each decision locks the reviewer's member
/// row and then the submission row and rechecks the reviewer's role, the status, the phase, and the revision, so only
/// the first valid action on the current revision takes effect; a second reviewer, a due automatic approval, an edit,
/// or a withdrawal makes a later action on the old state fail with the latest status. The decision cores require the
/// caller's transaction, so the automatic approval shares the publication path with a reviewer's approval.
/// </summary>
public sealed class ReviewService(
    MetashareDbContext db,
    TimeProvider clock,
    PublicationService publication,
    MemberWriteGuard guard,
    SubmissionCloser closer,
    ReviewPolicyService policy,
    SubmissionTimers timers,
    INotifier notifier,
    OpenSubmissionRecheck recheck,
    MemberReferences members,
    SubmissionEvents events)
{
    public const string OwnSubmission = "own_submission";
    public const string AwaitingCorrections = "awaiting_corrections";
    public const string NotAwaitingCorrections = "not_awaiting_corrections";

    public async Task<DecisionResult> ApproveAsync(Actor actor, Guid id, int? revision, string? comment, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var trimmedComment = OptionalText(comment, "comment");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        RequirePhase(submission, SubmissionPhases.AwaitingReview);
        await transaction.CreateSavepointAsync("approval", cancellationToken);
        try
        {
            var result = await ApproveLockedAsync(submission, RevisionKinds.Manual, actor.MemberId, trimmedComment, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (MetashareException ex) when (ex.Code == ConsequenceChanged)
        {
            // Nothing is published. The new consequence is stored with the submission, so the next decision is a fresh
            // one made with it in view.
            await transaction.RollbackToSavepointAsync("approval", cancellationToken);
            db.ChangeTracker.Clear();
            var reloaded = await closer.LockAsync(id, cancellationToken) ?? throw SubmissionViews.NotFound();
            await recheck.FlagAsync(reloaded, [ConsequenceIssue((IReadOnlyList<string>)ex.Details!["archivedRecordIds"]!)], cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw;
        }
        catch (MetashareException ex) when (ex.Code == CloseReasons.RequestObsolete)
        {
            // An archival or reassignment request that can no longer apply closes, and its author learns why.
            await transaction.RollbackToSavepointAsync("approval", cancellationToken);
            db.ChangeTracker.Clear();
            if (await closer.CloseAsync(id, SubmissionStatuses.Closed, CloseReasons.RequestObsolete, null, null, cancellationToken))
            {
                notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(id),
                    new { revision = submission.CurrentRevision, reason = CloseReasons.RequestObsolete, recordId = ex.Details?.GetValueOrDefault("recordId") });
                await db.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            throw;
        }
    }

    public const string ManualDecisionRequired = "manual_decision_required";

    public const string ConsequenceChanged = "consequence_changed";

    /// <summary>The finding that records the current consequence of a submission after it changed under review.</summary>
    public static ReviewIssue ConsequenceIssue(IReadOnlyList<string> archivedRecordIds) =>
        new(ConsequenceChanged, archivedRecordIds.Count > 0
            ? "Approving this submission now archives videos that lose their last valid file version. Review the consequence and decide again."
            : "Approving this submission no longer archives any video. Review the consequence and decide again.", RecordIds: archivedRecordIds);

    /// <summary>
    /// The archivals a reviewer has seen for the current revision: the latest recorded consequence, else the stored
    /// comparison of the revision.
    /// </summary>
    private static IReadOnlyList<string> ExpectedArchivals(SubmissionEntity submission, SubmissionViews views)
    {
        if (OpenSubmissionRecheck.ViewOf(submission)?.Issues.LastOrDefault(i => i.Code == ConsequenceChanged) is { } issue)
        {
            return [.. (issue.RecordIds ?? []).Order(StringComparer.Ordinal)];
        }
        return [.. views.StoredComparison(submission)
            .Where(r => r.Consequence == ProposalConsequences.ArchiveLastVersionLost).Select(r => r.Ref).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Publishes the current revision of a locked, pending submission as a whole and records the decision. Requires
    /// the caller's transaction. A hash that went live elsewhere or another blocking change throws, so the whole
    /// submission stays open; nothing is published in part.
    /// </summary>
    public async Task<DecisionResult> ApproveLockedAsync(SubmissionEntity submission, string kind, Guid? reviewerId, string? comment, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var now = clock.GetUtcNow();
        var views = await SubmissionViews.LoadAsync(db, members, [submission], cancellationToken);
        if (kind != RevisionKinds.Manual && ReviewActionKinds.ForItems(views.Proposal(submission)).Any(ReviewActionKinds.RequiresManualDecision))
        {
            // Reactivations and archival and reassignment requests never pass on a timer, whatever the settings say.
            throw new MetashareException(ErrorKind.Conflict, ManualDecisionRequired, "This submission needs a manual decision by a Moderator or Administrator.");
        }
        var expected = ExpectedArchivals(submission, views);
        var ids = await publication.PublishAsync(
            views.Proposal(submission),
            ProposalOutcomes.SubmitForReview,
            new PublicationAttribution(kind, submission.AuthorId, reviewerId, submission.Id, submission.CurrentRevision, submission.AuthorRole),
            evaluation =>
            {
                // The archival consequence is rechecked at publication; a changed consequence needs a fresh decision.
                if (!evaluation.ArchivedRefs.SequenceEqual(expected, StringComparer.Ordinal))
                {
                    throw new MetashareException(ErrorKind.Conflict, ConsequenceChanged,
                        "The consequence of approving this submission changed since it was reviewed. Review which videos will be archived and decide again.")
                    {
                        Details = new Dictionary<string, object?> { ["archivedRecordIds"] = evaluation.ArchivedRefs },
                    };
                }
            },
            cancellationToken);
        submission.Status = SubmissionStatuses.Approved;
        submission.DecidedAt = now;
        submission.DecidedBy = reviewerId;
        submission.DecisionKind = kind;
        submission.DecisionComment = comment;
        submission.DecidedRevision = submission.CurrentRevision;
        submission.RecordIds = JsonSerializer.Serialize(ids);
        submission.UpdatedAt = now;
        SubmissionCloser.ClearOpenState(submission);
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.Approved, submission.CurrentRevision);
        await db.SaveChangesAsync(cancellationToken);
        await closer.ReleaseAsync(submission.Id, cancellationToken);
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionApproved, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { revision = submission.CurrentRevision, decision = kind });
        await db.SaveChangesAsync(cancellationToken);
        return new DecisionResult(SubmissionStatuses.Approved, ids);
    }

    public async Task<DecisionResult> RejectAsync(Actor actor, Guid id, int? revision, string? reason, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var trimmed = RequiredReason(reason, "Explain the rejection to the author.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        RequirePhase(submission, SubmissionPhases.AwaitingReview);
        await closer.CloseAsync(submission.Id, SubmissionStatuses.Rejected, null, actor.MemberId, trimmed, cancellationToken);
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionRejected, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { revision = submission.CurrentRevision });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DecisionResult(SubmissionStatuses.Rejected);
    }

    /// <summary>
    /// Returns the whole submission for correction with a reason the author sees. Cancels the automatic approval,
    /// requires a manual decision for every later revision whatever the settings, makes the requesting reviewer the
    /// preferred reviewer of the next revision, and starts both correction deadlines from now with the intervals that
    /// apply at this moment. The reason is also kept in the submission's thread on the current revision.
    /// </summary>
    public async Task<DecisionResult> RequestChangesAsync(Actor actor, Guid id, int? revision, string? reason, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var trimmed = RequiredReason(reason, "Explain to the author what to change.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var settings = await policy.ReadSettingsAsync(cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        RequirePhase(submission, SubmissionPhases.AwaitingReview);

        var now = clock.GetUtcNow();
        var deadlines = CorrectionDeadlines.From(now, settings.Get(Core.Settings.ShareSettings.CorrectionReminderHours), settings.Get(Core.Settings.ShareSettings.CorrectionCloseHours));
        await timers.CancelApprovalAsync(submission.Id, cancellationToken);
        submission.Phase = SubmissionPhases.AwaitingCorrections;
        submission.AutoApproveAt = null;
        submission.ReviewReason = ReviewReasons.ChangesRequested;
        submission.ChangesRequestedCount += 1;
        submission.ChangesRequestedAt = now;
        submission.ChangesRequestedBy = actor.MemberId;
        submission.ChangesRequestedReason = trimmed;
        submission.PreferredReviewerId = actor.MemberId;
        submission.CorrectionRemindAt = deadlines.RemindAt;
        submission.CorrectionCloseAt = deadlines.CloseAt;
        submission.UpdatedAt = now;
        var request = new SubmissionCommentEntity
        {
            Id = Guid.CreateVersion7(now),
            SubmissionId = submission.Id,
            Revision = submission.CurrentRevision,
            AuthorId = actor.MemberId,
            Kind = CommentKinds.ChangesRequested,
            Body = trimmed,
            CreatedAt = now,
        };
        db.Add(request);
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.ChangesRequested, submission.CurrentRevision, request.Id);
        await db.SaveChangesAsync(cancellationToken);
        await db.Set<ReviewPresenceEntity>().Where(p => p.SubmissionId == submission.Id).ExecuteDeleteAsync(cancellationToken);
        await timers.ScheduleCorrectionsAsync(submission, cancellationToken);
        notifier.Notify(submission.AuthorId, NotificationKinds.ChangesRequested, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { revision = submission.CurrentRevision, remindAt = deadlines.RemindAt, closeAt = deadlines.CloseAt });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DecisionResult(SubmissionStatuses.Pending, Phase: submission.Phase, ReviewReason: submission.ReviewReason);
    }

    /// <summary>
    /// Cancels the automatic approval of the current revision at once and keeps the submission in the queue, marked for
    /// manual review, for this and all later revisions. Nothing is required of the author. When an approval completed
    /// first, the reviewer gets the latest status instead.
    /// </summary>
    public async Task<DecisionResult> RequireManualReviewAsync(Actor actor, Guid id, int? revision, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        var newlyRequired = submission.ManualReviewRequirement is null;
        submission.ManualReviewRequirement ??= ReviewReasons.ManualReviewRequired;
        if (newlyRequired)
        {
            events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.ManualReviewRequired, submission.CurrentRevision);
        }
        if (submission.Phase == SubmissionPhases.AwaitingReview)
        {
            await policy.CancelApprovalAsync(submission, submission.ManualReviewRequirement, cancellationToken);
        }
        else
        {
            submission.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new DecisionResult(SubmissionStatuses.Pending, Phase: submission.Phase, ReviewReason: submission.ReviewReason);
    }

    /// <summary>
    /// Closes a submission awaiting corrections before its deadline, with a reason the author sees. Releases its locks
    /// and claims once and publishes nothing; the author can reuse the work during the retention period.
    /// </summary>
    public async Task<DecisionResult> CloseAsync(Actor actor, Guid id, int? revision, string? reason, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var trimmed = RequiredReason(reason, "Explain to the author why the submission closes.");
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        if (submission.Phase != SubmissionPhases.AwaitingCorrections)
        {
            throw new MetashareException(ErrorKind.Conflict, NotAwaitingCorrections,
                "Only a submission awaiting corrections can be closed early. Reject it to end the review instead.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status, ["phase"] = submission.Phase },
            };
        }
        await closer.CloseAsync(submission.Id, SubmissionStatuses.Closed, CloseReasons.ReviewerClosure, actor.MemberId, trimmed, cancellationToken);
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(submission.Id),
            new { revision = submission.CurrentRevision, reason = CloseReasons.ReviewerClosure });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DecisionResult(SubmissionStatuses.Closed);
    }

    /// <summary>Pending submissions an actor could decide, for the community home.</summary>
    public Task<int> CountDecidableAsync(Actor actor, CancellationToken cancellationToken) =>
        db.Set<SubmissionEntity>().CountAsync(
            s => s.Status == SubmissionStatuses.Pending && s.Phase == SubmissionPhases.AwaitingReview && s.AuthorId != actor.MemberId, cancellationToken);

    public static void RequireReviewer(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ReviewSubmissions);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A decision must run inside the caller's transaction.");
        }
    }

    /// <summary>
    /// Locks the submission row and rechecks the author, the status, and the revision. Requires the caller's
    /// transaction. A competing decision waits for this lock and then sees the decided status.
    /// </summary>
    public async Task<SubmissionEntity> LockForDecisionAsync(Guid? reviewerId, Guid id, int? revision, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var submission = await closer.LockAsync(id, cancellationToken);
        if (submission is null || Retention.IsExpired(submission.RetainedUntil, clock.GetUtcNow()))
        {
            throw SubmissionViews.NotFound();
        }
        if (reviewerId is not null && submission.AuthorId == reviewerId)
        {
            throw new MetashareException(ErrorKind.Forbidden, OwnSubmission,
                "You cannot decide your own submission. Another Moderator or Administrator has to review it.");
        }
        if (submission.Status != SubmissionStatuses.Pending || submission.CurrentRevision != revision)
        {
            throw new MetashareException(ErrorKind.Conflict, "stale_decision",
                submission.Status == SubmissionStatuses.Pending
                    ? "This submission has a newer revision. Review the latest revision before deciding."
                    : $"This submission was already {submission.Status}. No further decision is possible.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status, ["revision"] = submission.CurrentRevision, ["phase"] = submission.Phase },
            };
        }
        return submission;
    }

    private static void RequirePhase(SubmissionEntity submission, string phase)
    {
        if (submission.Phase != phase)
        {
            throw new MetashareException(ErrorKind.Conflict, AwaitingCorrections,
                "This submission was returned to its author for corrections. Wait for the revision, or close it early.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status, ["revision"] = submission.CurrentRevision, ["phase"] = submission.Phase },
            };
        }
    }

    public static string RequiredReason(string? reason, string missingMessage)
    {
        var trimmed = reason?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw MetashareException.Validation([new FieldError("reason", "required", missingMessage)]);
        }
        if (AccountRules.CountCharacters(trimmed) > CatalogLimits.ReasonMaxLength)
        {
            throw MetashareException.Validation([new FieldError("reason", "length", $"Use at most {CatalogLimits.ReasonMaxLength:D} characters for the reason.")]);
        }
        return trimmed;
    }

    private static string? OptionalText(string? text, string field)
    {
        var trimmed = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (trimmed is not null && AccountRules.CountCharacters(trimmed) > CatalogLimits.ReasonMaxLength)
        {
            throw MetashareException.Validation([new FieldError(field, "length", $"Use at most {CatalogLimits.ReasonMaxLength:D} characters for the {field}.")]);
        }
        return trimmed;
    }
}
