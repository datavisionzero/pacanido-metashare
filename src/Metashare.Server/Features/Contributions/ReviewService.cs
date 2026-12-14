using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

public sealed record QueueItem(
    Guid Id,
    MemberRef Author,
    DateTimeOffset SubmittedAt,
    int Revision,
    IReadOnlyList<ProposalRecordSummary> Records,
    bool HasPotentialDuplicates = false);

public sealed record QueueList(IReadOnlyList<QueueItem> Items, int Total);

public sealed record ReviewDetail(
    Guid Id,
    MemberRef Author,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    IReadOnlyList<ProposalRecordSummary> Records,
    IReadOnlyList<PreviewRecord> Comparison,
    bool CanDecide,
    string? CannotDecideReason,
    DecisionView? Decision,
    IReadOnlyList<System.Text.Json.Nodes.JsonObject> Items,
    IReadOnlyList<DuplicateFlag> Duplicates,
    bool HasPotentialDuplicates,
    IReadOnlyDictionary<string, LinkedRecordView> LinkedRecords);

public sealed record DecisionResult(string Status, IReadOnlyDictionary<string, string>? RecordIds = null);

/// <summary>
/// The shared review queue. Moderators and Administrators decide the current revision of a submission as a whole;
/// reviewers cannot edit, merge, or approve a part of it. Authors never decide their own submission, not even a sole
/// Administrator. The submission row is locked for the decision, so only the first valid decision on the current
/// revision takes effect; a stale or repeated decision fails and reports the latest status. The decision cores
/// require the caller's transaction, so the scheduled-action runner can reuse them for automatic approval.
/// </summary>
public sealed class ReviewService(
    MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator, PublicationService publication, MemberWriteGuard guard, SubmissionCloser closer)
{
    public const string OwnSubmission = "own_submission";

    public async Task<QueueList> ListQueueAsync(Actor actor, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var pending = await db.Set<SubmissionEntity>().AsNoTracking()
            .Where(s => s.Status == SubmissionStatuses.Pending)
            .OrderBy(s => s.SubmittedAt).ThenBy(s => s.Id)
            .Take(500)
            .ToListAsync(cancellationToken);
        var total = await db.Set<SubmissionEntity>().CountAsync(s => s.Status == SubmissionStatuses.Pending, cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, pending, cancellationToken);
        return new QueueList(
            [.. pending.Select(s => new QueueItem(s.Id, new MemberRef(views.Username(s.AuthorId)), s.SubmittedAt, s.CurrentRevision, views.Records(s), s.HasPotentialDuplicates))],
            total);
    }

    public async Task<ReviewDetail> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            ?? throw SubmissionViews.NotFound();
        var views = await SubmissionViews.LoadAsync(db, [submission], cancellationToken);
        IReadOnlyList<PreviewRecord> comparison;
        IReadOnlyDictionary<string, LinkedRecordView> linked = new Dictionary<string, LinkedRecordView>();
        if (submission.Status == SubmissionStatuses.Pending)
        {
            // Pending work is compared with the published data as it is now.
            var evaluation = await evaluator.EvaluateAsync(views.Proposal(submission), ProposalOutcomes.SubmitForReview, new EvaluationOptions(Submission: submission.Id), cancellationToken);
            comparison = evaluation.Records;
            linked = evaluation.LinkedRecords;
        }
        else
        {
            comparison = views.StoredComparison(submission);
        }
        var own = submission.AuthorId == actor.MemberId;
        return new ReviewDetail(
            submission.Id,
            new MemberRef(views.Username(submission.AuthorId)),
            submission.Status,
            submission.CurrentRevision,
            submission.SubmittedAt,
            views.Records(submission),
            comparison,
            CanDecide: !own && submission.Status == SubmissionStatuses.Pending,
            CannotDecideReason: own ? OwnSubmission : null,
            views.Decision(submission),
            [.. views.Proposal(submission).Select(Proposals.ItemToJson)],
            views.Duplicates(submission),
            submission.HasPotentialDuplicates,
            linked);
    }

    public async Task<DecisionResult> ApproveAsync(Actor actor, Guid id, int? revision, string? comment, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var trimmedComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (trimmedComment is not null && AccountRules.CountCharacters(trimmedComment) > CatalogLimits.ReasonMaxLength)
        {
            throw MetashareException.Validation([new FieldError("comment", "length", $"Use at most {CatalogLimits.ReasonMaxLength:D} characters for the comment.")]);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        var result = await ApproveLockedAsync(submission, RevisionKinds.Manual, actor.MemberId, trimmedComment, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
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
        var views = await SubmissionViews.LoadAsync(db, [submission], cancellationToken);
        var ids = await publication.PublishAsync(
            views.Proposal(submission),
            ProposalOutcomes.SubmitForReview,
            new PublicationAttribution(kind, submission.AuthorId, reviewerId, submission.Id, submission.CurrentRevision, submission.AuthorRole),
            null,
            cancellationToken);
        submission.Status = SubmissionStatuses.Approved;
        submission.DecidedAt = now;
        submission.DecidedBy = reviewerId;
        submission.DecisionKind = kind;
        submission.DecisionComment = comment;
        submission.DecidedRevision = submission.CurrentRevision;
        submission.RecordIds = JsonSerializer.Serialize(ids);
        submission.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await closer.ReleaseAsync(submission.Id, cancellationToken);
        return new DecisionResult(SubmissionStatuses.Approved, ids);
    }

    public async Task<DecisionResult> RejectAsync(Actor actor, Guid id, int? revision, string? reason, CancellationToken cancellationToken)
    {
        RequireReviewer(actor);
        var trimmed = reason?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw MetashareException.Validation([new FieldError("reason", "required", "Explain the rejection to the author.")]);
        }
        if (AccountRules.CountCharacters(trimmed) > CatalogLimits.ReasonMaxLength)
        {
            throw MetashareException.Validation([new FieldError("reason", "length", $"Use at most {CatalogLimits.ReasonMaxLength:D} characters for the reason.")]);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ReviewSubmissions], cancellationToken);
        var submission = await LockForDecisionAsync(actor.MemberId, id, revision, cancellationToken);
        await closer.CloseAsync(submission.Id, SubmissionStatuses.Rejected, null, actor.MemberId, trimmed, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DecisionResult(SubmissionStatuses.Rejected);
    }

    /// <summary>Pending submissions an actor could decide, for the community home.</summary>
    public Task<int> CountDecidableAsync(Actor actor, CancellationToken cancellationToken) =>
        db.Set<SubmissionEntity>().CountAsync(s => s.Status == SubmissionStatuses.Pending && s.AuthorId != actor.MemberId, cancellationToken);

    private static void RequireReviewer(Actor actor)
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
        var submission = await closer.LockAsync(id, cancellationToken) ?? throw SubmissionViews.NotFound();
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
                Details = new Dictionary<string, object?> { ["status"] = submission.Status, ["revision"] = submission.CurrentRevision },
            };
        }
        return submission;
    }
}
