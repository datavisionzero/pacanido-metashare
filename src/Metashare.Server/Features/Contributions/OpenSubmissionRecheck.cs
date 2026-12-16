using System.Text.Json;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Scheduling;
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
/// records. Correction deadlines start only with an explicit Request Changes.
/// <para>
/// The cost inside the triggering transaction is bounded (decision record 0031, proposed decision 5): it rechecks at
/// most <see cref="InlineLimit"/> affected submissions itself, oldest first, and writes a durable
/// <see cref="DeferredKind"/> action for every other affected submission in one statement, including those another
/// transaction holds right now. The worker runs those right after the commit, against the catalog as it is then, so a
/// flood of similar pending names never makes a publication hold its locks for seconds, and a submission that was
/// locked elsewhere still learns of this publication. An automatic approval always rechecks everything before
/// publishing, and an approval revalidates the whole submission, so nothing invalid publishes in between.
/// </para>
/// </summary>
public sealed class OpenSubmissionRecheck(
    MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator, ReviewPolicyService policy, INotifier notifier, SubmissionEvents events)
{
    public static readonly IReadOnlyList<string> NextSteps = ["revise", "withdraw"];
    public const string NewDuplicate = "new_potential_duplicate";

    /// <summary>The most affected submissions one triggering transaction rechecks itself; the rest are deferred.</summary>
    public const int InlineLimit = 10;

    /// <summary>
    /// The scheduled action that rechecks one open submission after the commit of the change that affected it. The
    /// <c>submission.</c> prefix lets closing the submission cancel it like its other timers.
    /// </summary>
    public const string DeferredKind = "submission.recheck";

    /// <summary>Deferred rechecks run before reminders and automatic approvals that are due at the same time.</summary>
    public const short DeferredPriority = 15;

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
        var ids = submissionIds.Distinct().Order().ToArray();
        if (ids.Length == 0)
        {
            return;
        }
        // One statement locks the first affected submissions that no other transaction holds.
        var inline = await db.Set<SubmissionEntity>()
            .FromSql($"""
                SELECT * FROM submissions WHERE id = ANY({ids}) AND status = 'pending'
                ORDER BY id LIMIT {InlineLimit} FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        var rechecked = inline.Select(s => s.Id).ToHashSet();
        var deferred = ids.Where(id => !rechecked.Contains(id)).ToArray();
        if (deferred.Length > 0)
        {
            // One statement for the rest, whatever their number. The transaction ID keeps the rows of concurrent
            // publications apart; the handler merges the requests for one submission. Sorted inserts avoid deadlocks.
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO scheduled_actions (kind, subject_id, subject_revision, priority, due_at, created_at)
                SELECT {DeferredKind}, s.id::text, pg_current_xact_id()::text::bigint, {DeferredPriority}, {now}, {now}
                FROM submissions s WHERE s.id = ANY({deferred}) AND s.status = 'pending'
                ORDER BY s.id
                ON CONFLICT (kind, subject_id, subject_revision) DO NOTHING
                """, cancellationToken);
        }
        foreach (var submission in inline)
        {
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
            Proposals.FromJson(revision.Proposal), ProposalOutcomes.SubmitForReview, new EvaluationOptions(Submission: submission.Id, SkipPendingDuplicates: true), cancellationToken);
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

/// <summary>
/// Runs a deferred recheck of one open submission (<see cref="OpenSubmissionRecheck.DeferredKind"/>). Other pending
/// requests for the same submission that no worker holds are covered by this run, because their publications committed
/// before it reads the catalog, so it removes them first. It then locks the submission and flags it if the current
/// revision no longer passes.
/// </summary>
public sealed class DeferredRecheckHandler(OpenSubmissionRecheck recheck) : IScheduledActionHandler
{
    public string Kind => OpenSubmissionRecheck.DeferredKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(action.SubjectId, out var id))
        {
            return ScheduledActionOutcome.Obsolete;
        }
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM scheduled_actions WHERE id IN (
                SELECT id FROM scheduled_actions
                WHERE kind = {OpenSubmissionRecheck.DeferredKind} AND subject_id = {action.SubjectId} AND state = 'pending' AND id <> {action.Id}
                FOR UPDATE SKIP LOCKED)
            """, cancellationToken);
        var submission = await db.Set<SubmissionEntity>()
            .FromSql($"SELECT * FROM submissions WHERE id = {id} AND status = 'pending' FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (submission is null)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        var issues = await recheck.FindIssuesAsync(submission, cancellationToken);
        if (issues.Count == 0)
        {
            return ScheduledActionOutcome.Obsolete;
        }
        await recheck.FlagAsync(submission, issues, cancellationToken);
        return ScheduledActionOutcome.Done;
    }
}
