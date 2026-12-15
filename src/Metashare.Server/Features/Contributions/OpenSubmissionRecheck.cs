using System.Text.Json;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// A problem found when the catalog changed under an open submission. <c>ref</c> names the affected record of the
/// proposal, and <c>recordIds</c> the published records involved, which every member with catalog access can see.
/// An <c>archived_reference</c> names the archived record in <c>target</c>. Matches with other members' pending
/// submissions never appear here.
/// </summary>
public sealed record ReviewIssue(
    string Code,
    string Message,
    string? Ref = null,
    string? Field = null,
    IReadOnlyList<string>? RecordIds = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ArchivedReferenceTarget? Target = null);

/// <summary>The issues of a flagged submission and what the author may do next: revise or withdraw it.</summary>
public sealed record ReviewIssuesView(IReadOnlyList<ReviewIssue> Issues, IReadOnlyList<string> NextSteps);

/// <summary>
/// Rechecks open submissions when the catalog changes under them (decision record 0014): a hash went live on another
/// target, a newly published record is a potential duplicate that needs an explanation, or a unique name was taken.
/// A submission that no longer passes is flagged for manual review for this and all later revisions, its automatic
/// approval is cancelled, the author learns the cause and the permitted next steps, and reviewers see the affected
/// records. Correction deadlines start only with an explicit Request Changes. The recheck runs in the transaction of
/// the publication and skips submissions another transaction holds; those are rechecked by that transaction, and an
/// automatic approval always rechecks everything before publishing.
/// </summary>
public sealed class OpenSubmissionRecheck(
    MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator, ReviewPolicyService policy, INotifier notifier, SubmissionEvents events)
{
    public static readonly IReadOnlyList<string> NextSteps = ["revise", "withdraw"];
    public const string NewDuplicate = "new_potential_duplicate";

    /// <summary>Rechecks the open submissions a publication of these records and hashes may affect.</summary>
    public async Task AfterPublicationAsync(IReadOnlyCollection<string> recordIds, IReadOnlyCollection<string> hashes, Guid? publishedSubmission, CancellationToken cancellationToken)
    {
        var candidates = new HashSet<Guid>();
        if (recordIds.Count > 0)
        {
            var ids = recordIds.ToArray();
            candidates.UnionWith(await db.QueryAsync("""
                SELECT DISTINCT n.submission_id
                FROM submission_names n
                JOIN submissions s ON s.id = n.submission_id AND s.status = 'pending'
                JOIN record_names r ON r.record_type = n.record_type
                WHERE r.record_id = ANY(@ids)
                  AND (r.match_key = n.match_key OR r.match_key % n.match_key
                       OR (r.unique_scope IS NOT NULL AND r.unique_scope = n.unique_scope AND r.unique_key = n.unique_key))
                """, r => r.GetGuid(0), cancellationToken, RawSql.Param("ids", ids)));
        }
        if (hashes.Count > 0)
        {
            var values = hashes.Select(h => h.ToLowerInvariant()).ToArray();
            candidates.UnionWith(await db.QueryAsync("""
                SELECT s.id
                FROM submissions s
                JOIN submission_revisions v ON v.submission_id = s.id AND v.revision = s.current_revision
                WHERE s.status = 'pending' AND EXISTS (
                    SELECT 1 FROM jsonb_array_elements(v.proposal -> 'items') AS i,
                         jsonb_array_elements(CASE WHEN jsonb_typeof(i -> 'versions') = 'array' THEN i -> 'versions' ELSE '[]'::jsonb END) AS x
                    WHERE lower(x ->> 'oshash') = ANY(@hashes))
                """, r => r.GetGuid(0), cancellationToken, RawSql.Param("hashes", values)));
        }
        if (publishedSubmission is { } self)
        {
            candidates.Remove(self);
        }
        await RecheckAsync(candidates, cancellationToken);
    }

    /// <summary>
    /// Rechecks the open submissions whose current revision corrects one of these file versions, after the version
    /// ended (removal, reassignment, block, cleanup) or a confirmation filled one of its empty details: the correction
    /// now conflicts with the published state, and the author has to resolve it.
    /// </summary>
    public async Task AfterVersionsChangedAsync(IReadOnlyCollection<(string VideoId, string VersionId)> versions, CancellationToken cancellationToken)
    {
        if (versions.Count == 0)
        {
            return;
        }
        var keys = versions.Select(v => $"{v.VideoId}/{v.VersionId}").Distinct(StringComparer.Ordinal).ToArray();
        var candidates = await db.QueryAsync("""
            SELECT s.id
            FROM submissions s
            JOIN submission_revisions v ON v.submission_id = s.id AND v.revision = s.current_revision
            WHERE s.status = 'pending' AND EXISTS (
                SELECT 1 FROM jsonb_array_elements(v.proposal -> 'items') AS i,
                     jsonb_array_elements(CASE WHEN jsonb_typeof(i -> 'versionCorrections') = 'array' THEN i -> 'versionCorrections' ELSE '[]'::jsonb END) AS c
                WHERE (i ->> 'ref') || '/' || (c ->> 'versionId') = ANY(@keys))
            """, r => r.GetGuid(0), cancellationToken, RawSql.Param("keys", keys));
        await RecheckAsync(candidates, cancellationToken);
    }

    /// <summary>
    /// Rechecks the open submissions whose current revision mentions an archived record, such as a link to it: the
    /// author has to reactivate it in the proposal, choose a replacement, or remove the link.
    /// </summary>
    public async Task AfterArchivalAsync(string recordId, Guid? causingSubmission, CancellationToken cancellationToken)
    {
        var needle = $"\"{recordId}\"";
        var candidates = await db.QueryAsync("""
            SELECT s.id
            FROM submissions s
            JOIN submission_revisions v ON v.submission_id = s.id AND v.revision = s.current_revision
            WHERE s.status = 'pending' AND strpos(v.proposal::text, @needle) > 0
            """, r => r.GetGuid(0), cancellationToken, RawSql.Param("needle", needle));
        await RecheckAsync(candidates.Where(id => id != causingSubmission), cancellationToken);
    }

    /// <summary>Rechecks every open submission, for changes that may affect any of them, such as new requirements.</summary>
    public async Task RecheckAllOpenAsync(CancellationToken cancellationToken)
    {
        var ids = await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Status == SubmissionStatuses.Pending).Select(s => s.Id).ToListAsync(cancellationToken);
        await RecheckAsync(ids, cancellationToken);
    }

    public async Task RecheckAsync(IEnumerable<Guid> submissionIds, CancellationToken cancellationToken)
    {
        foreach (var id in submissionIds.Distinct().Order())
        {
            var submission = await db.Set<SubmissionEntity>()
                .FromSql($"SELECT * FROM submissions WHERE id = {id} AND status = 'pending' FOR UPDATE SKIP LOCKED")
                .SingleOrDefaultAsync(cancellationToken);
            if (submission is null)
            {
                continue;
            }
            var issues = await FindIssuesAsync(submission, cancellationToken);
            if (issues.Count > 0)
            {
                await FlagAsync(submission, issues, cancellationToken);
            }
        }
    }

    /// <summary>Evaluates the current revision against the catalog as it is now and returns what no longer passes.</summary>
    public async Task<IReadOnlyList<ReviewIssue>> FindIssuesAsync(SubmissionEntity submission, CancellationToken cancellationToken)
    {
        var revision = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .SingleAsync(r => r.SubmissionId == submission.Id && r.Revision == submission.CurrentRevision, cancellationToken);
        var evaluation = await evaluator.EvaluateAsync(
            Proposals.FromJson(revision.Proposal), ProposalOutcomes.SubmitForReview, new EvaluationOptions(Submission: submission.Id), cancellationToken);
        return IssuesOf(evaluation, JsonSerializer.Deserialize<List<DuplicateFlag>>(revision.Duplicates, EvaluatedProposal.JsonOptions) ?? []);
    }

    /// <summary>The errors of a fresh evaluation and the published duplicates that were not visible at acceptance.</summary>
    public static IReadOnlyList<ReviewIssue> IssuesOf(EvaluatedProposal evaluation, IReadOnlyList<DuplicateFlag> stored)
    {
        var issues = new List<ReviewIssue>();
        var matchesByRef = evaluation.Duplicates.ToDictionary(
            d => d.Ref, d => d.Matches.Where(m => m.Kind == DuplicateKinds.Published && m.RecordId is not null).Select(m => m.RecordId!).ToList(), StringComparer.Ordinal);
        foreach (var error in evaluation.Errors)
        {
            issues.Add(new ReviewIssue(error.Code, error.Message, error.Ref, error.Field,
                error.Ref is not null && matchesByRef.TryGetValue(error.Ref, out var related) && related.Count > 0 ? related : null, error.Target));
        }
        var known = stored.SelectMany(f => f.Matches.Select(m => (f.Ref, m.RecordId))).ToHashSet();
        foreach (var flag in evaluation.Duplicates)
        {
            var fresh = flag.Matches.Where(m => m.Kind == DuplicateKinds.Published && m.RecordId is not null && !known.Contains((flag.Ref, m.RecordId))).Select(m => m.RecordId!).ToList();
            if (fresh.Count > 0 && !issues.Any(i => i.Ref == flag.Ref && i.Code == ProposalEvaluator.ExplanationRequired))
            {
                issues.Add(new ReviewIssue(NewDuplicate,
                    "A record published after this submission looks like this one. A reviewer has to decide whether it is a duplicate.", flag.Ref, null, fresh));
            }
        }
        return issues;
    }

    /// <summary>
    /// Flags the submission for manual review with the issues: cancels the automatic approval, keeps the requirement
    /// for later revisions, and notifies the author (and reviewers about new potential duplicates) once per new finding.
    /// </summary>
    public async Task FlagAsync(SubmissionEntity submission, IReadOnlyList<ReviewIssue> issues, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(issues, EvaluatedProposal.JsonOptions);
        var changed = submission.ReviewIssues != json;
        submission.ManualReviewRequirement ??= ReviewReasons.ConflictFound;
        submission.ReviewIssues = json;
        submission.UpdatedAt = clock.GetUtcNow();
        if (submission.AutoApproveAt is not null || submission.ReviewReason == ReviewReasons.AutomaticApproval)
        {
            await policy.CancelApprovalAsync(submission, ReviewReasons.ConflictFound, cancellationToken);
        }
        else
        {
            if (submission.Phase == SubmissionPhases.AwaitingReview)
            {
                submission.ReviewReason = ReviewReasons.ConflictFound;
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        if (!changed)
        {
            return;
        }
        var subject = SubmissionTimers.Subject(submission.Id);
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.IssuesFound, submission.CurrentRevision);
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionConflict, NotificationSubjects.Submission, subject,
            new { revision = submission.CurrentRevision, causes = issues.Select(i => i.Code).Distinct().ToList(), nextSteps = NextSteps });
        if (issues.Any(i => i.Code is NewDuplicate or ProposalEvaluator.ExplanationRequired))
        {
            foreach (var reviewer in await policy.EligibleReviewersAsync(submission.AuthorId, cancellationToken))
            {
                notifier.Notify(reviewer, NotificationKinds.ReviewPotentialDuplicates, NotificationSubjects.Review, subject, new { revision = submission.CurrentRevision });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    public static ReviewIssuesView? ViewOf(SubmissionEntity submission) =>
        submission.ReviewIssues is null
            ? null
            : new ReviewIssuesView(JsonSerializer.Deserialize<List<ReviewIssue>>(submission.ReviewIssues, EvaluatedProposal.JsonOptions) ?? [], NextSteps);
}
