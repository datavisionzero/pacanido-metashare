using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// One pending submission in the queue. <c>manualReview</c> says whether it waits for a manual decision, and
/// <c>reviewReason</c> why; <c>automaticApprovalAt</c> is the stored deadline of an eligible submission.
/// <c>reviewers</c> lists who is reviewing the current revision right now.
/// </summary>
public sealed record QueueItem(
    Guid Id,
    MemberRef Author,
    DateTimeOffset SubmittedAt,
    int Revision,
    IReadOnlyList<ProposalRecordSummary> Records,
    bool HasPotentialDuplicates = false,
    string Phase = SubmissionPhases.AwaitingReview,
    bool ManualReview = true,
    string? ReviewReason = null,
    DateTimeOffset? AutomaticApprovalAt = null,
    bool IsResubmission = false,
    MemberRef? PreferredReviewer = null,
    IReadOnlyList<MemberRef>? Reviewers = null,
    DateTimeOffset? CorrectionCloseAt = null,
    DateTimeOffset UpdatedAt = default,
    bool CanDecide = true);

/// <summary>A warning for Administrators, such as pending submissions that no eligible reviewer can decide.</summary>
public sealed record QueueWarning(string Code, string Message, int Count);

public sealed record QueueList(IReadOnlyList<QueueItem> Items, int Total, QueuePreferences? Applied = null, IReadOnlyList<QueueWarning>? Warnings = null);

/// <summary>
/// A reviewer's sort order and filters. <c>sort</c> is <c>default</c> (manual review first, then timer-eligible, oldest
/// first within each), <c>submitted_asc</c>, or <c>submitted_desc</c>. <c>phase</c> is <c>awaiting_review</c> (the
/// default), <c>awaiting_corrections</c>, or <c>all</c>.
/// </summary>
public sealed record QueuePreferences(
    string? Sort = null,
    string? Contributor = null,
    string? RecordType = null,
    DateTimeOffset? SubmittedFrom = null,
    DateTimeOffset? SubmittedTo = null,
    bool? PotentialDuplicates = null,
    bool? Resubmission = null,
    bool? ManualReview = null,
    string? Phase = null)
{
    public bool IsEmpty => this == new QueuePreferences();
}

public sealed record ChangesRequestedView(string Reason, MemberRef? Reviewer, DateTimeOffset At, int Count);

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
    IReadOnlyDictionary<string, LinkedRecordView> LinkedRecords,
    string Phase = SubmissionPhases.AwaitingReview,
    bool ManualReview = true,
    string? ReviewReason = null,
    string? ManualReviewRequirement = null,
    DateTimeOffset? AutomaticApprovalAt = null,
    ChangesRequestedView? ChangesRequested = null,
    DateTimeOffset? CorrectionRemindAt = null,
    DateTimeOffset? CorrectionCloseAt = null,
    MemberRef? PreferredReviewer = null,
    ReviewIssuesView? Issues = null,
    IReadOnlyList<MemberRef>? Reviewers = null,
    IReadOnlyList<RevisionSummary>? Revisions = null,
    string? ClosedReason = null,
    bool NoEligibleReviewer = false);

public sealed record PresenceRequest(int? Revision);

/// <summary>
/// The shared review queue, the review page, each reviewer's saved queue preferences, and who is reviewing what.
/// Reading never touches a timer or a lock. Presence is a heartbeat per pending revision that counts for
/// <see cref="PresenceTimeout"/>; it clears when the reviewer leaves or becomes inactive, or when the revision leaves the
/// queue, and has no effect on record locks.
/// </summary>
public sealed class ReviewQueueService(MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator, ReviewPolicyService policy, MemberReferences members,
    ContentReports.ContributionRedaction redaction)
{
    public static readonly TimeSpan PresenceTimeout = TimeSpan.FromMinutes(2);
    public const int MaxQueue = 2000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<QueueList> ListQueueAsync(Actor actor, QueuePreferences? query, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        var applied = query is null || query.IsEmpty ? await LoadPreferencesAsync(actor.MemberId, cancellationToken) : query;
        Validate(applied);
        var now = clock.GetUtcNow();

        var pending = await db.Set<SubmissionEntity>().AsNoTracking()
            .Where(s => s.Status == SubmissionStatuses.Pending)
            .OrderBy(s => s.SubmittedAt).ThenBy(s => s.Id)
            .Take(MaxQueue)
            .ToListAsync(cancellationToken);
        var present = await PresenceAsync(pending, now, cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, members, pending, cancellationToken,
            extraMembers: pending.Select(s => s.PreferredReviewerId).Concat(present.Values.SelectMany(p => p).Select(id => (Guid?)id)));
        var presence = Present(present, views.Member);

        IEnumerable<SubmissionEntity> filtered = pending;
        var phase = applied.Phase ?? SubmissionPhases.AwaitingReview;
        if (phase != "all")
        {
            filtered = filtered.Where(s => s.Phase == phase);
        }
        if (applied.Contributor is { Length: > 0 } contributor)
        {
            filtered = filtered.Where(s => string.Equals(views.Username(s.AuthorId), contributor, StringComparison.OrdinalIgnoreCase));
        }
        if (applied.RecordType is { Length: > 0 } type)
        {
            filtered = filtered.Where(s => views.Proposal(s).Any(i => i.Type.ToWire() == type));
        }
        if (applied.SubmittedFrom is { } from)
        {
            filtered = filtered.Where(s => s.SubmittedAt >= from);
        }
        if (applied.SubmittedTo is { } to)
        {
            filtered = filtered.Where(s => s.SubmittedAt <= to);
        }
        if (applied.PotentialDuplicates is { } duplicates)
        {
            filtered = filtered.Where(s => s.HasPotentialDuplicates == duplicates);
        }
        if (applied.Resubmission is { } resubmission)
        {
            filtered = filtered.Where(s => IsResubmission(s) == resubmission);
        }
        if (applied.ManualReview is { } manual)
        {
            filtered = filtered.Where(s => (s.AutoApproveAt is null) == manual);
        }
        var ordered = (applied.Sort ?? "default") switch
        {
            "submitted_asc" => filtered.OrderBy(s => s.SubmittedAt).ThenBy(s => s.Id),
            "submitted_desc" => filtered.OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id),
            _ => filtered.OrderBy(s => s.AutoApproveAt is null ? 0 : 1).ThenBy(s => s.SubmittedAt).ThenBy(s => s.Id),
        };
        // A withheld record is named by its ID in the queue, as in the submission lists (decision record 0021).
        var titles = await redaction.ForAsync([], [], cancellationToken);
        var items = ordered.Take(500).Select(s => new QueueItem(
            s.Id,
            views.Member(s.AuthorId),
            s.SubmittedAt,
            s.CurrentRevision,
            [.. views.Records(s).Select(r => r with { Title = titles.Title(r.RecordId ?? r.Ref, r.Title) })],
            s.HasPotentialDuplicates,
            s.Phase,
            s.AutoApproveAt is null,
            s.ReviewReason,
            s.AutoApproveAt,
            IsResubmission(s),
            s.PreferredReviewerId is { } preferred ? views.Member(preferred) : null,
            presence.GetValueOrDefault(s.Id, []),
            s.CorrectionCloseAt,
            s.UpdatedAt,
            s.AuthorId != actor.MemberId)).ToList();

        IReadOnlyList<QueueWarning>? warnings = null;
        if (actor.Role == Role.Administrator)
        {
            var reviewers = await policy.EligibleReviewersAsync(null, cancellationToken);
            var undecidable = pending.Count(s => s.Phase == SubmissionPhases.AwaitingReview && s.AutoApproveAt is null && !reviewers.Any(r => r != s.AuthorId));
            if (undecidable > 0)
            {
                warnings = [new QueueWarning("no_eligible_reviewer",
                    "Some submissions need a manual decision but no other Moderator or Administrator can decide them. Promote an existing member to Moderator, or ask the author to withdraw.",
                    undecidable)];
            }
        }
        return new QueueList(items, items.Count, applied, warnings ?? []);
    }

    public async Task<ReviewDetail> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        var now = clock.GetUtcNow();
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (submission is null || Retention.IsExpired(submission.RetainedUntil, now))
        {
            throw SubmissionViews.NotFound();
        }
        var present = await PresenceAsync([submission], now, cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, members, [submission], cancellationToken,
            extraMembers: [submission.PreferredReviewerId, submission.ChangesRequestedBy, .. present.Values.SelectMany(p => p).Select(id => (Guid?)id)]);
        var presence = Present(present, views.Member);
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
            linked = await evaluator.LinkedNamesAsync(views.Proposal(submission), cancellationToken);
        }
        // Hidden content stays in the stored proposal, so approval preserves it, but the review screen leaves it out like
        // the comparison does; reviewers inspect it in the content review (decision record 0021).
        var proposal = views.Proposal(submission);
        var redactor = await redaction.ForAsync(proposal, comparison, cancellationToken);
        comparison = [.. comparison.Select(redactor.Record)];
        var own = submission.AuthorId == actor.MemberId;
        var noReviewer = submission.Status == SubmissionStatuses.Pending
            && !(await policy.EligibleReviewersAsync(submission.AuthorId, cancellationToken)).Any();
        return new ReviewDetail(
            submission.Id,
            views.Member(submission.AuthorId),
            submission.Status,
            submission.CurrentRevision,
            submission.SubmittedAt,
            [.. views.Records(submission).Select(r => r with { Title = redactor.Title(r.RecordId ?? r.Ref, r.Title) })],
            comparison,
            CanDecide: !own && submission.Status == SubmissionStatuses.Pending,
            CannotDecideReason: own ? ReviewService.OwnSubmission : null,
            views.Decision(submission),
            [.. proposal.Select(redactor.Item).Select(Proposals.ItemToJson)],
            views.Duplicates(submission),
            submission.HasPotentialDuplicates,
            linked,
            submission.Phase,
            submission.AutoApproveAt is null,
            submission.ReviewReason,
            submission.ManualReviewRequirement,
            submission.AutoApproveAt,
            ChangesRequestedOf(submission, views),
            submission.CorrectionRemindAt,
            submission.CorrectionCloseAt,
            submission.PreferredReviewerId is { } preferred ? views.Member(preferred) : null,
            OpenSubmissionRecheck.ViewOf(submission),
            presence.GetValueOrDefault(submission.Id, []),
            await views.RevisionsAsync(db, submission, cancellationToken),
            submission.ClosedReason,
            noReviewer);
    }

    public static ChangesRequestedView? ChangesRequestedOf(SubmissionEntity submission, SubmissionViews views) =>
        submission.ChangesRequestedAt is { } at && submission.ChangesRequestedReason is { } reason
            ? new ChangesRequestedView(reason, submission.ChangesRequestedBy is { } by ? views.Member(by) : null, at, submission.ChangesRequestedCount)
            : null;

    public async Task<QueuePreferences> GetPreferencesAsync(Actor actor, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        return await LoadPreferencesAsync(actor.MemberId, cancellationToken);
    }

    /// <summary>Saves the reviewer's own sort order and filters; nobody else's view changes.</summary>
    public async Task<QueuePreferences> SavePreferencesAsync(Actor actor, QueuePreferences? preferences, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        preferences ??= new QueuePreferences();
        Validate(preferences);
        var now = clock.GetUtcNow();
        var json = JsonSerializer.Serialize(preferences, Json);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review_queue_preferences (member_id, preferences, updated_at) VALUES ({actor.MemberId}, {json}::jsonb, {now})
            ON CONFLICT (member_id) DO UPDATE SET preferences = excluded.preferences, updated_at = excluded.updated_at
            """, cancellationToken);
        return preferences;
    }

    /// <summary>Records that the reviewer is looking at the current pending revision.</summary>
    public async Task<IReadOnlyList<MemberRef>> HeartbeatAsync(Actor actor, Guid id, int? revision, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        var now = clock.GetUtcNow();
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
            ?? throw SubmissionViews.NotFound();
        if (submission.Status != SubmissionStatuses.Pending || submission.CurrentRevision != revision)
        {
            throw new MetashareException(ErrorKind.Conflict, "stale_decision", "This revision is no longer in the queue. Load the latest state.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status, ["revision"] = submission.CurrentRevision, ["phase"] = submission.Phase },
            };
        }
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO review_presence (submission_id, member_id, revision, last_seen_at) VALUES ({id}, {actor.MemberId}, {submission.CurrentRevision}, {now})
            ON CONFLICT (submission_id, member_id) DO UPDATE SET revision = excluded.revision, last_seen_at = excluded.last_seen_at
            """, cancellationToken);
        var present = await PresenceAsync([submission], now, cancellationToken);
        var refs = await members.LoadAsync(present.Values.SelectMany(p => p), cancellationToken);
        return Present(present, refs.Of).GetValueOrDefault(id, []);
    }

    public async Task LeaveAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        await db.Set<ReviewPresenceEntity>().Where(p => p.SubmissionId == id && p.MemberId == actor.MemberId).ExecuteDeleteAsync(cancellationToken);
    }

    private static bool IsResubmission(SubmissionEntity submission) =>
        submission.ChangesRequestedCount > 0 && submission.Phase == SubmissionPhases.AwaitingReview;

    /// <summary>The present reviewers of each submission as member references, ordered by username.</summary>
    private static Dictionary<Guid, IReadOnlyList<MemberRef>> Present(Dictionary<Guid, IReadOnlyList<Guid>> present, Func<Guid, MemberRef> member) =>
        present.ToDictionary(p => p.Key, p => (IReadOnlyList<MemberRef>)[.. p.Value.Select(member).OrderBy(m => m.Username, StringComparer.Ordinal)]);

    /// <summary>The members currently reviewing each submission's pending revision.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<Guid>>> PresenceAsync(IReadOnlyList<SubmissionEntity> submissions, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ids = submissions.Select(s => s.Id).ToArray();
        var since = now - PresenceTimeout;
        var rows = await db.Set<ReviewPresenceEntity>().AsNoTracking()
            .Where(p => ids.Contains(p.SubmissionId) && p.LastSeenAt > since)
            .Join(db.Set<MemberEntity>(), p => p.MemberId, m => m.Id, (p, m) => new { p.SubmissionId, p.Revision, p.MemberId, m.Status, m.Role })
            .ToListAsync(cancellationToken);
        var current = submissions.ToDictionary(s => s.Id);
        return rows
            .Where(r => current[r.SubmissionId] is { Status: SubmissionStatuses.Pending, Phase: SubmissionPhases.AwaitingReview } s && s.CurrentRevision == r.Revision
                && r.Status == MemberStatus.Active && RolePermissions.Has(r.Role, Permission.ReviewSubmissions))
            .GroupBy(r => r.SubmissionId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)[.. g.Select(r => r.MemberId)]);
    }

    private async Task<QueuePreferences> LoadPreferencesAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var stored = await db.Set<ReviewQueuePreferencesEntity>().AsNoTracking().SingleOrDefaultAsync(p => p.MemberId == memberId, cancellationToken);
        return stored is null ? new QueuePreferences() : JsonSerializer.Deserialize<QueuePreferences>(stored.Preferences, Json) ?? new QueuePreferences();
    }

    private static void Validate(QueuePreferences preferences)
    {
        var errors = new FieldErrors();
        if (preferences.Sort is not (null or "default" or "submitted_asc" or "submitted_desc"))
        {
            errors.Add("sort", "invalid_value", "Sort by default, submitted_asc, or submitted_desc.");
        }
        if (preferences.Phase is not (null or "all" or SubmissionPhases.AwaitingReview or SubmissionPhases.AwaitingCorrections))
        {
            errors.Add("phase", "invalid_value", "Filter by awaiting_review, awaiting_corrections, or all.");
        }
        if (preferences.RecordType is { Length: > 0 } type && !RecordTypes.TryParse(type, out _))
        {
            errors.Add("recordType", "invalid_value", "Choose a known record type.");
        }
        if (preferences.Contributor is { Length: > 64 })
        {
            errors.Add("contributor", "length", "Enter a username.");
        }
        errors.ThrowIfAny();
    }
}
