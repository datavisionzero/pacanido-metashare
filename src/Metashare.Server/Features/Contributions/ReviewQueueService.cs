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

/// <summary>One page of the queue. <c>total</c> counts every pending submission that matches the filters.</summary>
public sealed record QueueList(IReadOnlyList<QueueItem> Items, int Total, QueuePreferences? Applied = null, IReadOnlyList<QueueWarning>? Warnings = null,
    int Page = 1, int PageSize = ReviewQueueService.DefaultPageSize, string? NextCursor = null, bool HasMore = false);

/// <summary>
/// A reviewer's sort order and filters. <c>sort</c> is <c>default</c> (manual review first, then timer-eligible, oldest
/// first within each), <c>submitted_asc</c>, or <c>submitted_desc</c>. <c>phase</c> is <c>awaiting_review</c> (the
/// default), <c>awaiting_corrections</c>, or <c>all</c>. Each flag filters both ways: <c>true</c> keeps only the matching
/// submissions, <c>false</c> only the others, and null shows all. <c>returnedToMe</c> keeps resubmissions whose
/// preferred reviewer is the viewer.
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
    string? Phase = null,
    bool? ReturnedToMe = null)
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
    bool NoEligibleReviewer = false,
    IReadOnlyList<PreviewIssue>? Warnings = null,
    IReadOnlyList<PreviewIssue>? Improvements = null);

public sealed record PresenceRequest(int? Revision);

/// <summary>The submission <b>Next in queue</b> opens, or null when no other submission the viewer can decide matches.</summary>
public sealed record NextInQueue(Guid? Id);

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

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<QueueList> ListQueueAsync(Actor actor, QueuePreferences? query, CancellationToken cancellationToken, int? page = null, int? pageSize = null, string? cursor = null)
    {
        ReviewService.RequireReviewer(actor);
        var applied = query is null || query.IsEmpty ? await LoadPreferencesAsync(actor.MemberId, cancellationToken) : query;
        Validate(applied);
        var (pageNumber, size) = Paging(page, pageSize);
        var now = clock.GetUtcNow();

        // Every pending submission counts: the filters and the order run in PostgreSQL and the page is cut there, so no
        // submission is ever hidden behind a fixed cap.
        var filtered = Filter(db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Status == SubmissionStatuses.Pending), applied, actor.MemberId);
        var total = await filtered.CountAsync(cancellationToken);
        if (cursor is not null)
        {
            var (at, key) = WebList.Parse(cursor);
            if (key[0] is not ('0' or '1') || !Guid.TryParseExact(key[1..], "N", out var id))
            {
                throw WebList.InvalidCursor();
            }
            filtered = After(filtered, applied.Sort, at, id, key[0] == '1');
        }
        var ordered = (applied.Sort ?? "default") switch
        {
            "submitted_asc" => filtered.OrderBy(s => s.SubmittedAt).ThenBy(s => s.Id),
            "submitted_desc" => filtered.OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id),
            _ => filtered.OrderBy(s => s.AutoApproveAt == null ? 0 : 1).ThenBy(s => s.SubmittedAt).ThenBy(s => s.Id),
        };
        var pending = await ordered.Skip(cursor is null ? WebList.Offset(pageNumber, size) : 0).Take(size + 1).ToListAsync(cancellationToken);
        string? next = null;
        if (pending.Count > size)
        {
            pending.RemoveAt(size);
            var last = pending[^1];
            next = WebList.Cursor(last.SubmittedAt, (last.AutoApproveAt is null ? "0" : "1") + last.Id.ToString("N"));
        }
        var present = await PresenceAsync(pending, now, cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, members, pending, cancellationToken,
            extraMembers: pending.Select(s => s.PreferredReviewerId).Concat(present.Values.SelectMany(p => p).Select(id => (Guid?)id)));
        var presence = Present(present, views.Member);

        // A withheld record is named by its ID in the queue, as in the submission lists (decision record 0021).
        var titles = await redaction.ForAsync([], [], cancellationToken);
        var items = pending.Select(s => new QueueItem(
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
            // Counted over every pending submission, whatever the filters and the page.
            var reviewers = await policy.EligibleReviewersAsync(null, cancellationToken);
            var undecidable = reviewers.Count > 1 ? 0 : await db.Set<SubmissionEntity>().AsNoTracking()
                .Where(s => s.Status == SubmissionStatuses.Pending && s.Phase == SubmissionPhases.AwaitingReview && s.AutoApproveAt == null)
                .Where(s => reviewers.Count == 0 || s.AuthorId == reviewers[0])
                .CountAsync(cancellationToken);
            if (undecidable > 0)
            {
                warnings = [new QueueWarning("no_eligible_reviewer",
                    "Some submissions need a manual decision but no other Moderator or Administrator can decide them. Promote an existing member to Moderator, or ask the author to withdraw.",
                    undecidable)];
            }
        }
        return new QueueList(items, total, applied, warnings ?? [], pageNumber, size, next, next is not null);
    }

    /// <summary>
    /// The submission <b>Next in queue</b> opens after <paramref name="currentId"/>: the next one in the reviewer's filtered
    /// order across every page, not only the loaded one (vision: Next in queue preserves the current filters). The
    /// position of the current submission comes from its submission time, its ID, and, in the default order, whether it
    /// waited for a manual decision, so it holds after the submission left the queue. Submissions the viewer authored are
    /// skipped because they cannot decide them; past the end the order starts again from the top.
    /// </summary>
    public async Task<NextInQueue> NextAsync(Actor actor, Guid currentId, QueuePreferences? query, CancellationToken cancellationToken)
    {
        ReviewService.RequireReviewer(actor);
        var applied = query is null || query.IsEmpty ? await LoadPreferencesAsync(actor.MemberId, cancellationToken) : query;
        Validate(applied);
        var sort = applied.Sort ?? "default";
        var candidates = Filter(db.Set<SubmissionEntity>().AsNoTracking()
            .Where(s => s.Status == SubmissionStatuses.Pending && s.AuthorId != actor.MemberId && s.Id != currentId), applied, actor.MemberId);
        IQueryable<SubmissionEntity> Ordered(IQueryable<SubmissionEntity> source) => sort switch
        {
            "submitted_asc" => source.OrderBy(s => s.SubmittedAt).ThenBy(s => s.Id),
            "submitted_desc" => source.OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id),
            _ => source.OrderBy(s => s.AutoApproveAt == null ? 0 : 1).ThenBy(s => s.SubmittedAt).ThenBy(s => s.Id),
        };

        var current = await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Id == currentId)
            .Select(s => new { s.Id, s.SubmittedAt, s.Status, s.AutoApproveAt, s.ReviewReason })
            .SingleOrDefaultAsync(cancellationToken);
        if (current is not null)
        {
            var at = current.SubmittedAt;
            var id = current.Id;
            // A decision clears the timer, but the review reason still says whether the submission was timer-eligible.
            var timer = current.Status == SubmissionStatuses.Pending
                ? current.AutoApproveAt is not null
                : current.ReviewReason == ReviewReasons.AutomaticApproval;
            var after = After(candidates, sort, at, id, timer);
            var next = await Ordered(after).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(cancellationToken);
            if (next is not null)
            {
                return new NextInQueue(next);
            }
        }
        return new NextInQueue(await Ordered(candidates).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(cancellationToken));
    }

    private static IQueryable<SubmissionEntity> After(IQueryable<SubmissionEntity> candidates, string? sort, DateTimeOffset at, Guid id, bool timer) =>
        sort switch
        {
            "submitted_desc" => candidates.Where(s => s.SubmittedAt < at || (s.SubmittedAt == at && s.Id.CompareTo(id) < 0)),
            "submitted_asc" => candidates.Where(s => s.SubmittedAt > at || (s.SubmittedAt == at && s.Id.CompareTo(id) > 0)),
            _ when timer => candidates.Where(s => s.AutoApproveAt != null && (s.SubmittedAt > at || (s.SubmittedAt == at && s.Id.CompareTo(id) > 0))),
            _ => candidates.Where(s => s.AutoApproveAt != null || s.SubmittedAt > at || (s.SubmittedAt == at && s.Id.CompareTo(id) > 0)),
        };

    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    private static (int Page, int Size) Paging(int? page, int? pageSize)
    {
        var errors = new FieldErrors();
        if (page is < 1)
        {
            errors.Add("page", "invalid_value", "Pages start at 1.");
        }
        if (pageSize is < 1 or > MaxPageSize)
        {
            errors.Add("pageSize", "invalid_value", $"Show 1 to {MaxPageSize:D} submissions per page.");
        }
        errors.ThrowIfAny();
        return (page ?? 1, pageSize ?? DefaultPageSize);
    }

    /// <summary>The queue filters as a PostgreSQL query. The record type is read from the current revision's proposal.</summary>
    private IQueryable<SubmissionEntity> Filter(IQueryable<SubmissionEntity> query, QueuePreferences applied, Guid viewerId)
    {
        var phase = applied.Phase ?? SubmissionPhases.AwaitingReview;
        if (phase != "all")
        {
            query = query.Where(s => s.Phase == phase);
        }
        if (applied.Contributor is { Length: > 0 } contributor)
        {
            var normalized = Metashare.Core.Accounts.AccountRules.NormalizeUsername(contributor);
            query = query.Where(s => db.Set<MemberEntity>().Any(m => m.Id == s.AuthorId && m.UsernameNormalized == normalized));
        }
        if (applied.RecordType is { Length: > 0 } type)
        {
            var fragment = JsonSerializer.Serialize(new { items = new[] { new { type } } });
            query = query.Where(s => db.Set<SubmissionRevisionEntity>()
                .Any(r => r.SubmissionId == s.Id && r.Revision == s.CurrentRevision && EF.Functions.JsonContains(r.Proposal, fragment)));
        }
        if (applied.SubmittedFrom is { } from)
        {
            query = query.Where(s => s.SubmittedAt >= from);
        }
        if (applied.SubmittedTo is { } to)
        {
            query = query.Where(s => s.SubmittedAt <= to);
        }
        if (applied.PotentialDuplicates is { } duplicates)
        {
            query = query.Where(s => s.HasPotentialDuplicates == duplicates);
        }
        if (applied.Resubmission is { } resubmission)
        {
            query = resubmission
                ? query.Where(s => s.ChangesRequestedCount > 0 && s.Phase == SubmissionPhases.AwaitingReview)
                : query.Where(s => !(s.ChangesRequestedCount > 0 && s.Phase == SubmissionPhases.AwaitingReview));
        }
        if (applied.ManualReview is { } manual)
        {
            query = manual ? query.Where(s => s.AutoApproveAt == null) : query.Where(s => s.AutoApproveAt != null);
        }
        if (applied.ReturnedToMe is true)
        {
            query = query.Where(s => s.PreferredReviewerId == viewerId && s.ChangesRequestedCount > 0 && s.Phase == SubmissionPhases.AwaitingReview);
        }
        return query;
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
        IReadOnlyList<PreviewIssue> warnings = [];
        IReadOnlyList<PreviewIssue> improvements = [];
        if (submission.Status == SubmissionStatuses.Pending)
        {
            // Pending work is compared with the published data as it is now, with the same requirement warnings and
            // optional improvements the author's preview showed (vision: quality checks).
            var evaluation = await evaluator.EvaluateAsync(views.Proposal(submission), ProposalOutcomes.SubmitForReview, new EvaluationOptions(Submission: submission.Id), cancellationToken);
            comparison = evaluation.Records;
            linked = evaluation.LinkedRecords;
            warnings = evaluation.Warnings;
            improvements = evaluation.Improvements ?? [];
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
            noReviewer,
            warnings,
            improvements);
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
