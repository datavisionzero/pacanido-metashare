using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>Why a submission was withdrawn or closed without a review decision.</summary>
public static class CloseReasons
{
    public const string Withdrawn = "withdrawn";
    public const string Suspension = "suspension";
    public const string Demotion = "demotion";
    public const string Archival = "archival";

    /// <summary>A reassignment request whose reserved OSHash or target video changed, so it can no longer apply.</summary>
    public const string RequestObsolete = "request_obsolete";
    public const string CorrectionDeadline = "correction_deadline";
    public const string ReviewerClosure = "reviewer_closure";
    public const string Deletion = "account_deletion";

    /// <summary>The record the submission targets was merged into another record and retired.</summary>
    public const string RecordMerged = "record_merged";
}

/// <summary>
/// The single internal operation that ends an open submission without publishing it: withdrawal by the author,
/// rejection by a reviewer, or closure by the system (suspension, demotion, archival, a missed correction deadline).
/// It requires the caller's transaction, locks the submission row, and does nothing when the submission is no longer
/// open, so a repeated or competing call never acts twice. It releases all record locks, name claims, and external ID claims and cancels
/// every scheduled action for the submission (kinds starting with <c>submission.</c>, subject = submission ID).
/// Published records stay unchanged, and the submission's revisions are kept for the retention period: it schedules
/// the deletion reminder and the deletion, and reads hide the submission once <c>retained_until</c> has passed.
/// </summary>
public sealed class SubmissionCloser(
    MetashareDbContext db, TimeProvider clock, RecordLockService locks, SubmissionTimers timers, ExternalIdClaimService claims, SubmissionEvents events)
{
    public const string ScheduledKindPrefix = "submission.";

    /// <summary>The subject ID of scheduled actions about a submission.</summary>
    public static string SubjectId(Guid submissionId) => submissionId.ToString("D");

    /// <summary>Locks the submission row for a state change, or returns null when it does not exist.</summary>
    public Task<SubmissionEntity?> LockAsync(Guid submissionId, CancellationToken cancellationToken) =>
        db.Set<SubmissionEntity>()
            .FromSql($"SELECT * FROM submissions WHERE id = {submissionId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Closes an open submission with <paramref name="status"/> <c>withdrawn</c>, <c>rejected</c>, or <c>closed</c>.
    /// Returns false when it was not open. A rejection names the reviewer and reason; the other states a close reason,
    /// and an early closure by a reviewer also names the reviewer and reason.
    /// </summary>
    public async Task<bool> CloseAsync(
        Guid submissionId, string status, string? closeReason, Guid? reviewerId, string? decisionReason, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Closing a submission must run inside a transaction.");
        }
        if (status is not (SubmissionStatuses.Withdrawn or SubmissionStatuses.Rejected or SubmissionStatuses.Closed))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Close with withdrawn, rejected, or closed.");
        }
        var submission = await LockAsync(submissionId, cancellationToken);
        if (submission is null || submission.Status != SubmissionStatuses.Pending)
        {
            return false;
        }
        var now = clock.GetUtcNow();
        submission.Status = status;
        submission.DecidedAt = now;
        submission.UpdatedAt = now;
        submission.DecidedRevision = submission.CurrentRevision;
        if (status == SubmissionStatuses.Rejected)
        {
            submission.DecidedBy = reviewerId;
            submission.DecisionKind = "manual";
            submission.DecisionReason = decisionReason;
        }
        else
        {
            submission.ClosedReason = closeReason ?? (status == SubmissionStatuses.Withdrawn ? CloseReasons.Withdrawn : "closed");
            if (reviewerId is not null)
            {
                submission.DecidedBy = reviewerId;
                submission.DecisionKind = "manual";
                submission.DecisionReason = decisionReason;
            }
        }
        ClearOpenState(submission);
        submission.RetainedUntil = Retention.DeleteAt(now);
        events.Record(submission.AuthorId, submission.Id, status switch
        {
            SubmissionStatuses.Rejected => SubmissionEventKinds.Rejected,
            SubmissionStatuses.Withdrawn => SubmissionEventKinds.Withdrawn,
            _ => SubmissionEventKinds.Closed,
        }, submission.CurrentRevision);
        await db.SaveChangesAsync(cancellationToken);
        await ReleaseAsync(submissionId, cancellationToken);
        await timers.ScheduleSubmissionRetentionAsync(submissionId, now, cancellationToken);
        return true;
    }

    /// <summary>Clears the queue state that only an open submission has: timers, correction deadlines, and the phase.</summary>
    public static void ClearOpenState(SubmissionEntity submission)
    {
        submission.Phase = SubmissionPhases.AwaitingReview;
        submission.AutoApproveAt = null;
        submission.CorrectionRemindAt = null;
        submission.CorrectionCloseAt = null;
    }

    /// <summary>
    /// Releases locks, name claims, external ID claims, and request claims and cancels scheduled actions, for every way a submission
    /// leaves the open state. Claims are deleted by submission ID, so a repeated release never touches another holder.
    /// </summary>
    public async Task ReleaseAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        await locks.ReleaseAsync(submissionId, cancellationToken);
        await claims.ReleaseSubmissionAsync(submissionId, cancellationToken);
        await db.Set<Archive.RequestClaimEntity>().Where(c => c.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<SubmissionNameEntity>().Where(n => n.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<ReviewPresenceEntity>().Where(p => p.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);
        await timers.CancelByPrefixAsync(SubjectId(submissionId), ScheduledKindPrefix, cancellationToken);
    }

    /// <summary>Rewrites the names an open submission introduces, for duplicate checks of other proposals.</summary>
    public async Task ClaimNamesAsync(Guid submissionId, EvaluatedProposal evaluation, IReadOnlyDictionary<string, RecordDocument> current, CancellationToken cancellationToken)
    {
        await db.Set<SubmissionNameEntity>().Where(n => n.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);
        foreach (var item in evaluation.NormalizedItems)
        {
            var document = RecordDocuments.FromJson(item.Type, item.Document);
            var before = current.GetValueOrDefault(item.Ref);
            var introduced = ProposalEvaluator.IntroducedNames(item, document, before);
            short position = 0;
            foreach (var name in introduced)
            {
                var key = NameNormalizer.Normalize(name);
                var primary = name == document.Label;
                var scope = primary ? UniqueNames.ScopeFor(document) : null;
                db.Add(new SubmissionNameEntity
                {
                    SubmissionId = submissionId,
                    Ref = item.Ref,
                    Position = position++,
                    RecordType = item.Type.ToWire(),
                    Name = name,
                    NameKey = key,
                    MatchKey = NameNormalizer.FoldUmlautSpellings(key),
                    UniqueScope = scope,
                    UniqueKey = scope is null ? null : UniqueNames.KeyFor(document),
                });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
