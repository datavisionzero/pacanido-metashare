using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

public sealed record ApiProfileRef(string Id, long? Revision);

public sealed record ApiReviewRoute(string Route, string Reason, int? AutomaticApprovalHours = null, bool NoEligibleReviewer = false);

public sealed record ApiPreview(
    bool Valid,
    string Outcome,
    ApiReviewRoute Review,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<PreviewIssue> Errors,
    IReadOnlyList<PreviewIssue> Warnings,
    IReadOnlyList<JsonObject> Conflicts,
    IReadOnlyList<DuplicateFlag> Duplicates,
    IReadOnlyDictionary<string, LinkedRecordView> LinkedRecords,
    IReadOnlyDictionary<string, int> CurrentRevisions,
    ApiProfileRef Profile,
    string? PreviewToken,
    IReadOnlyList<PreviewIssue>? Improvements = null);

public sealed record ApiSubmitResult(
    string Outcome,
    Guid? SubmissionId = null,
    int? Revision = null,
    string? Status = null,
    string? Phase = null,
    ApiReviewRoute? Review = null,
    IReadOnlyDictionary<string, string>? RecordIds = null);

public sealed record ApiSubmissionRecord(
    string Ref,
    string Type,
    string Action,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? RecordId);

public sealed record ApiDecision(string Outcome, string Method, MemberRef? Reviewer, string? Reason, string? Comment, DateTimeOffset DecidedAt);

public sealed record ApiDeadlines(
    DateTimeOffset? AutomaticApprovalAt = null,
    DateTimeOffset? CorrectionRemindAt = null,
    DateTimeOffset? CorrectionCloseAt = null,
    DateTimeOffset? RetainedUntil = null);

public sealed record ApiSubmissionSummary(
    Guid Id,
    string Status,
    string? Phase,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<ApiSubmissionRecord> Records,
    ApiDecision? Decision,
    string? ClosedReason,
    string? ReviewReason,
    ApiDeadlines Deadlines,
    bool HasPotentialDuplicates,
    int FeedbackCount);

public sealed record ApiRevisionSummary(int Revision, DateTimeOffset CreatedAt, string? Source);

/// <summary>
/// One revision of an own submission: its items in the shape a client sends, and what changed since the previous
/// revision (<c>comparedWith</c> is null for the first revision, which has no <c>changes</c>).
/// </summary>
public sealed record ApiSubmissionRevision(
    Guid SubmissionId,
    int Revision,
    DateTimeOffset CreatedAt,
    string Source,
    IReadOnlyList<JsonObject> Items,
    int? ComparedWith,
    IReadOnlyList<RevisionRecordView>? Changes,
    IReadOnlyDictionary<string, LinkedRecordView> LinkedRecords);

public sealed record ApiChangesRequested(string Reason, MemberRef? Reviewer, DateTimeOffset At, int Count);

public sealed record ApiSubmissionDetail(
    Guid Id,
    string Status,
    string? Phase,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<ApiSubmissionRecord> Records,
    ApiDecision? Decision,
    string? ClosedReason,
    string? ReviewReason,
    ApiDeadlines Deadlines,
    bool HasPotentialDuplicates,
    int FeedbackCount,
    IReadOnlyList<JsonObject> Items,
    IReadOnlyList<PreviewRecord> Comparison,
    IReadOnlyList<DuplicateFlag> Duplicates,
    ReviewIssuesView? Issues,
    ApiChangesRequested? ChangesRequested,
    IReadOnlyList<ApiRevisionSummary> Revisions,
    IReadOnlyDictionary<string, int> CurrentRevisions);

public sealed record ApiSubmissionPage(
    IReadOnlyList<ApiSubmissionSummary> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Next,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Checkpoint);

public sealed record ApiComment(
    Guid Id,
    int Revision,
    string Kind,
    MemberRef Author,
    bool ByYou,
    Guid? ParentId,
    CommentTarget? Target,
    string Body,
    DateTimeOffset CreatedAt);

public sealed record ApiCommentList(IReadOnlyList<ApiComment> Items);

public sealed record ApiSubmissionEvent(string Kind, DateTimeOffset At, int? Revision, ApiComment? Comment, ApiDecision? Decision);

public sealed record ApiSubmissionChange(
    Guid SubmissionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ApiSubmissionSummary? Submission,
    IReadOnlyList<ApiSubmissionEvent> Events);

public sealed record ApiSubmissionChangePage(
    IReadOnlyList<ApiSubmissionChange> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Next,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Checkpoint);

public sealed record ApiDraftSummary(
    Guid Id,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ApiSubmissionRecord> Records);

public sealed record ApiDraft(
    Guid Id,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<ApiSubmissionRecord> Records,
    IReadOnlyList<JsonObject> Items,
    ApiProfileRef Profile,
    IReadOnlyDictionary<string, int> CurrentRevisions);

public sealed record ApiDraftList(IReadOnlyList<ApiDraftSummary> Items);

/// <summary>
/// Builds Contribution API responses from the views of the shared services. Every read goes through the shared
/// service first, which checks the permission and ownership and applies the content restrictions; this class only
/// reshapes the result and adds identifiers the contract names.
/// </summary>
public sealed class ContributionApiViews(
    MetashareDbContext db,
    ContributionService contributions,
    DraftService drafts,
    SubmissionCommentService comments,
    ApiProposals proposals,
    ProfileStore profiles,
    MemberReferences members)
{
    public async Task<ApiPreview> PreviewAsync(PreviewView view, IEnumerable<ProposalItem> items, CancellationToken cancellationToken)
    {
        var profile = view.Profile is { } p ? new ApiProfileRef(p.Id, p.Revision) : await ActiveProfileAsync(cancellationToken);
        return new ApiPreview(
            view.Errors.Count == 0,
            view.Outcome,
            RouteOf(view.Review),
            view.Records,
            view.Errors,
            view.Warnings,
            ApiConflicts.ToApi(view.Conflicts ?? []),
            view.Duplicates ?? [],
            view.LinkedRecords ?? new Dictionary<string, LinkedRecordView>(),
            await proposals.CurrentRevisionsAsync(items, cancellationToken),
            profile,
            view.PreviewToken,
            view.Improvements ?? []);
    }

    public static ApiReviewRoute RouteOf(ReviewRouteView? route) => route is null
        ? new ApiReviewRoute("manual_decision", "manual_review_required")
        : new ApiReviewRoute(route.Route, route.Reason, route.AutomaticApprovalHours, route.NoEligibleReviewer);

    /// <summary>The submission result with the route the submission actually took.</summary>
    public async Task<ApiSubmitResult> SubmitResultAsync(SubmitResult result, CancellationToken cancellationToken)
    {
        if (result.Outcome == "published" || result.SubmissionId is not { } id)
        {
            return new ApiSubmitResult(result.Outcome, Review: new ApiReviewRoute("publish_directly", "direct_publication"), RecordIds: result.RecordIds);
        }
        var submission = await db.Set<SubmissionEntity>().AsNoTracking().SingleAsync(s => s.Id == id, cancellationToken);
        var route = submission.AutoApproveAt is { } due
            ? new ApiReviewRoute("timed_approval", submission.ReviewReason ?? "automatic_approval", (int)Math.Ceiling((due - submission.UpdatedAt).TotalHours))
            : new ApiReviewRoute("manual_decision", submission.ReviewReason ?? "manual_review_required");
        return new ApiSubmitResult(result.Outcome, id, result.Revision ?? submission.CurrentRevision, submission.Status, submission.Phase, route);
    }

    public static ApiSubmissionRecord RecordOf(ProposalRecordSummary record) =>
        new(record.Ref, record.Type, record.Action, record.Title,
            record.RecordId ?? (record.Action == ProposalAction.Create.ToWire() ? null : record.Ref));

    public async Task<IReadOnlyList<ApiSubmissionSummary>> SummariesAsync(Actor actor, IReadOnlyList<SubmissionItem> items, CancellationToken cancellationToken)
    {
        var ids = items.Select(i => i.Id).ToArray();
        var feedback = await FeedbackCountsAsync(actor, ids, cancellationToken);
        return [.. items.Select(i => SummaryOf(i, feedback.GetValueOrDefault(i.Id)))];
    }

    public static ApiSubmissionSummary SummaryOf(SubmissionItem item, int feedbackCount) => new(
        item.Id,
        item.Status,
        item.Status == SubmissionStatuses.Pending ? item.Phase : null,
        item.Revision,
        item.SubmittedAt,
        item.UpdatedAt ?? item.DecidedAt ?? item.SubmittedAt,
        item.DecidedAt,
        [.. item.Records.Select(RecordOf)],
        DecisionOf(item.Status, item.Decision, item.DecidedAt),
        item.ClosedReason,
        item.ReviewReason,
        new ApiDeadlines(item.AutomaticApprovalAt, item.CorrectionRemindAt, item.CorrectionCloseAt, item.RetainedUntil),
        item.HasPotentialDuplicates,
        feedbackCount);

    /// <summary>The decision of an approved or rejected submission; withdrawals and closures carry their reason instead.</summary>
    public static ApiDecision? DecisionOf(string status, DecisionView? decision, DateTimeOffset? decidedAt) =>
        status is SubmissionStatuses.Approved or SubmissionStatuses.Rejected && decidedAt is { } at
            ? new ApiDecision(
                status,
                decision?.Kind is RevisionKindsWire.Automatic ? "automatic" : decision?.Kind is RevisionKindsWire.Direct ? "direct" : "manual",
                decision?.Reviewer,
                decision?.Reason,
                decision?.Comment,
                at)
            : null;

    public async Task<ApiSubmissionSummary> SummaryAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var detail = await contributions.GetOwnAsync(actor, id, cancellationToken);
        var feedback = await FeedbackCountsAsync(actor, [id], cancellationToken);
        var updated = await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Id == id).Select(s => s.UpdatedAt).SingleAsync(cancellationToken);
        return new ApiSubmissionSummary(
            detail.Id, detail.Status, detail.Status == SubmissionStatuses.Pending ? detail.Phase : null, detail.Revision, detail.SubmittedAt, updated,
            detail.DecidedAt, [.. detail.Records.Select(RecordOf)], DecisionOf(detail.Status, detail.Decision, detail.DecidedAt), detail.ClosedReason,
            detail.ReviewReason, new ApiDeadlines(detail.AutomaticApprovalAt, detail.CorrectionRemindAt, detail.CorrectionCloseAt, detail.RetainedUntil),
            detail.Duplicates.Count > 0, feedback.GetValueOrDefault(id));
    }

    public async Task<ApiSubmissionDetail> DetailAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var detail = await contributions.GetOwnAsync(actor, id, cancellationToken);
        var summary = await SummaryAsync(actor, id, cancellationToken);
        var items = Proposals.FromJson(new JsonObject { ["items"] = new JsonArray([.. detail.Items.Select(i => (JsonNode)i.DeepClone())]) }.ToJsonString());
        var sources = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => r.SubmissionId == id).ToDictionaryAsync(r => r.Revision, r => r.Source, cancellationToken);
        return new ApiSubmissionDetail(
            summary.Id, summary.Status, summary.Phase, summary.Revision, summary.SubmittedAt, summary.UpdatedAt, summary.DecidedAt, summary.Records,
            summary.Decision, summary.ClosedReason, summary.ReviewReason, summary.Deadlines, summary.HasPotentialDuplicates, summary.FeedbackCount,
            await proposals.ToApiAsync(items, cancellationToken),
            detail.Comparison,
            detail.Duplicates,
            detail.Issues,
            detail.ChangesRequested is { } changes ? new ApiChangesRequested(changes.Reason, changes.Reviewer, changes.At, changes.Count) : null,
            [.. detail.Revisions.Select(r => new ApiRevisionSummary(r.Revision, r.CreatedAt, sources.GetValueOrDefault(r.Revision) ?? "web"))],
            detail.Status == SubmissionStatuses.Pending ? await proposals.CurrentRevisionsAsync(items, cancellationToken) : new Dictionary<string, int>());
    }

    /// <summary>A stored revision of the author's own submission and what changed since the previous one.</summary>
    public async Task<ApiSubmissionRevision> RevisionAsync(Actor actor, Guid submissionId, int revision, RevisionComparisonService comparisons, CancellationToken cancellationToken)
    {
        var (stored, items) = await comparisons.OwnRevisionAsync(actor, submissionId, revision, cancellationToken);
        RevisionComparisonView? changes = null;
        if (revision > 1)
        {
            try
            {
                changes = await comparisons.CompareAsync(actor, submissionId, revision - 1, revision, asReviewer: false, cancellationToken);
            }
            catch (Metashare.Core.Errors.MetashareException ex) when (ex.Code == "revision_not_found")
            {
                // The previous revision is no longer kept; the revision itself still reads.
            }
        }
        return new ApiSubmissionRevision(
            submissionId, revision, stored.CreatedAt, stored.Source ?? "web",
            await proposals.ToApiAsync(items, cancellationToken),
            changes?.From,
            changes?.Records,
            changes?.LinkedRecords ?? new Dictionary<string, LinkedRecordView>());
    }

    /// <summary>The items of the author's submission at a revision, for revisions sent against an older revision.</summary>
    public async Task<IReadOnlyList<ProposalItem>> ItemsAtAsync(Guid submissionId, int revision, CancellationToken cancellationToken)
    {
        var stored = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => r.SubmissionId == submissionId && r.Revision == revision).Select(r => r.Proposal).SingleOrDefaultAsync(cancellationToken);
        return stored is null ? [] : Proposals.FromJson(stored);
    }

    public async Task<ApiDraft> DraftAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var view = await drafts.GetAsync(actor, id, cancellationToken);
        return await DraftOfAsync(view, cancellationToken);
    }

    public async Task<ApiDraft> DraftOfAsync(DraftView view, CancellationToken cancellationToken)
    {
        var items = Proposals.FromJson(new JsonObject { ["items"] = new JsonArray([.. view.Items.Select(i => (JsonNode)i.DeepClone())]) }.ToJsonString());
        var stored = await db.Set<DraftEntity>().AsNoTracking().Where(d => d.Id == view.Id)
            .Select(d => new { d.CreatedAt, d.ProfileId, d.ProfileRevision }).SingleOrDefaultAsync(cancellationToken);
        var profile = stored?.ProfileId is { } profileId ? new ApiProfileRef(profileId, stored.ProfileRevision) : await ActiveProfileAsync(cancellationToken);
        return new ApiDraft(
            view.Id, view.Version, view.CreatedAt ?? stored?.CreatedAt ?? view.UpdatedAt, view.UpdatedAt, view.ExpiresAt,
            [.. DraftService.Summarize(items).Select(RecordOf)],
            await proposals.ToApiAsync(items, cancellationToken),
            profile,
            await proposals.CurrentRevisionsAsync(items, cancellationToken));
    }

    public static ApiDraftSummary DraftSummaryOf(DraftSummary summary) =>
        new(summary.Id, summary.Version, summary.CreatedAt ?? summary.UpdatedAt, summary.UpdatedAt, summary.ExpiresAt, [.. summary.Records.Select(RecordOf)]);

    public async Task<ApiCommentList> CommentsAsync(Actor actor, Guid submissionId, CancellationToken cancellationToken)
    {
        var list = await comments.ListAsync(actor, submissionId, asReviewer: false, cancellationToken);
        return new ApiCommentList([.. list.Items.Select(CommentOf)]);
    }

    public static ApiComment CommentOf(CommentView view) =>
        new(view.Id, view.Revision, view.Kind, view.Author with { PictureImageId = null }, view.ByContributor, view.ParentId, view.Target, view.Body, view.CreatedAt);

    public async Task<ApiProfileRef> ActiveProfileAsync(CancellationToken cancellationToken)
    {
        var active = await profiles.GetActiveAsync(cancellationToken);
        return new ApiProfileRef(active.Id, active.PublisherRevision);
    }

    /// <summary>Comments of Moderators and Administrators on each of the author's submissions.</summary>
    private async Task<Dictionary<Guid, int>> FeedbackCountsAsync(Actor actor, Guid[] ids, CancellationToken cancellationToken) =>
        ids.Length == 0
            ? []
            : await db.Set<SubmissionCommentEntity>().AsNoTracking()
                .Where(c => ids.Contains(c.SubmissionId) && c.AuthorId != actor.MemberId)
                .GroupBy(c => c.SubmissionId)
                .ToDictionaryAsync(g => g.Key, g => g.Count(), cancellationToken);

    /// <summary>The decision kinds stored on submissions.</summary>
    private static class RevisionKindsWire
    {
        public const string Automatic = Catalog.RevisionKinds.Automatic;
        public const string Direct = Catalog.RevisionKinds.Direct;
    }

    public MemberReferences Members => members;
}
