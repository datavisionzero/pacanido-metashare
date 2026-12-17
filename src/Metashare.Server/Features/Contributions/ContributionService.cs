using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Profiles;
using Metashare.Server.Features.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// The preview of a proposal. A token is issued only when nothing blocks it. <c>conflicts</c> lists intervening catalog
/// changes that need a decision, <c>duplicates</c> the potential duplicates, and <c>linkedRecords</c> the names of the
/// published records the proposal links to.
/// </summary>
public sealed record PreviewView(
    string? PreviewToken,
    string Outcome,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<PreviewIssue> Warnings,
    IReadOnlyList<PreviewIssue> Errors,
    IReadOnlyList<MergeConflict>? Conflicts = null,
    IReadOnlyList<DuplicateFlag>? Duplicates = null,
    IReadOnlyDictionary<string, LinkedRecordView>? LinkedRecords = null,
    ReviewRouteView? Review = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProfileContextView? Profile = null,
    IReadOnlyList<PreviewIssue>? Improvements = null);

/// <summary>The profile ID and revision a proposal was evaluated under.</summary>
public sealed record ProfileContextView(string Id, long? Revision);

/// <summary>
/// What confirming will do under the current policy: <c>publish_directly</c>, <c>timed_approval</c> after
/// <c>automaticApprovalHours</c>, or <c>manual_decision</c>, with the reason. <c>noEligibleReviewer</c> warns that no other
/// Moderator or Administrator could decide the submission right now.
/// </summary>
public sealed record ReviewRouteView(string Route, string Reason, int? AutomaticApprovalHours = null, bool NoEligibleReviewer = false);

/// <summary><c>submitted</c> or <c>revised</c> with a submission ID and revision, or <c>published</c> with the record ID of each reference.</summary>
public sealed record SubmitResult(
    string Outcome,
    Guid? SubmissionId = null,
    IReadOnlyDictionary<string, string>? RecordIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Revision = null);

public sealed record DecisionView(string Kind, MemberRef? Reviewer = null, string? Reason = null, string? Comment = null);

public sealed record SubmissionItem(
    Guid Id,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<ProposalRecordSummary> Records,
    DecisionView? Decision,
    bool HasPotentialDuplicates = false,
    string? ClosedReason = null,
    string Phase = SubmissionPhases.AwaitingReview,
    string? ReviewReason = null,
    DateTimeOffset? AutomaticApprovalAt = null,
    DateTimeOffset? CorrectionRemindAt = null,
    DateTimeOffset? CorrectionCloseAt = null,
    DateTimeOffset? RetainedUntil = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? UpdatedAt = null,
    // The reviewer's reason while the author's corrections are awaited, so Home and My contributions show it first.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangesRequestedReason = null);

public sealed record SubmissionDetail(
    Guid Id,
    string Status,
    int Revision,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<ProposalRecordSummary> Records,
    DecisionView? Decision,
    IReadOnlyList<PreviewRecord> Comparison,
    IReadOnlyList<System.Text.Json.Nodes.JsonObject> Items,
    IReadOnlyList<DuplicateFlag> Duplicates,
    IReadOnlyList<RevisionSummary> Revisions,
    string? ClosedReason,
    string Phase = SubmissionPhases.AwaitingReview,
    string? ReviewReason = null,
    DateTimeOffset? AutomaticApprovalAt = null,
    ChangesRequestedView? ChangesRequested = null,
    DateTimeOffset? CorrectionRemindAt = null,
    DateTimeOffset? CorrectionCloseAt = null,
    ReviewIssuesView? Issues = null,
    DateTimeOffset? RetainedUntil = null,
    // Names of linked records, so the comparison reads links (also removed ones) as names instead of IDs.
    IReadOnlyDictionary<string, LinkedRecordView>? LinkedRecords = null);

public sealed record RevisionSummary(int Revision, DateTimeOffset CreatedAt);

public sealed record SubmissionList(IReadOnlyList<SubmissionItem> Items, int Total, int Changes, int Pending);

public sealed record LimitUsage(string Limit, long Maximum, long Usage);

/// <summary>A member's limits on unpublished work and the current usage.</summary>
public sealed record LimitsView(LimitUsage OpenSubmissions, LimitUsage Drafts, LimitUsage RecordsPerSubmission, LimitUsage UnpublishedImages);

/// <summary>
/// Preview and submission of proposals, revision and withdrawal of open submissions, and the author's view of their
/// submissions. The web app must preview and confirm with a token bound to the draft or submission revision and the
/// comparison. Other entry points can submit without a preview and pass through exactly the same checks. Every write
/// re-checks the member inside its transaction and decides between direct publication and review from the locked
/// member row and settings; everyone else enters the shared review queue, and a submission locks the records it edits.
/// </summary>
public sealed class ContributionService(
    MetashareDbContext db,
    TimeProvider clock,
    DraftService drafts,
    ProposalEvaluator evaluator,
    PublicationService publication,
    ShareSettingsStore settings,
    MemberWriteGuard guard,
    RecordLockService locks,
    SubmissionCloser closer,
    UnpublishedImageUsage images,
    IDataProtectionProvider dataProtection,
    ReviewPolicyService policy,
    SubmissionTimers timers,
    ExternalIdClaimService claims,
    ContentReports.ContributionRedaction redaction,
    Archive.RequestClaims requestClaims,
    MemberReferences members,
    SubmissionEvents events,
    HashModeration.ConflictClaims conflictClaims)
{
    public const string NoEligibleReviewer = "no_eligible_reviewer";

    private static readonly Permission[] Permissions = [Permission.ContributeChanges, Permission.ManageOwnSubmissions];

    /// <summary>A proposal submitted without a stored draft needs only the permission to contribute (decision record 0022).</summary>
    private static readonly Permission[] ProposePermissions = [Permission.ContributeChanges];

    /// <summary>Withdrawing is managing one's own submission.</summary>
    private static readonly Permission[] AuthorPermissions = [Permission.ManageOwnSubmissions];

    private IDataProtector TokenProtector => dataProtection.CreateProtector("Metashare.PreviewToken.v1");

    public async Task<PreviewView> PreviewDraftAsync(
        Actor actor, Guid draftId, int? version, CancellationToken cancellationToken, IReadOnlyList<MergeResolution>? resolutions = null, bool flagClaims = true)
    {
        DraftService.RequireContributor(actor);
        var draft = await drafts.LoadOwnAsync(actor, draftId, cancellationToken);
        if (version != draft.Version)
        {
            throw new MetashareException(ErrorKind.Conflict, "draft_conflict", "This draft changed in the meantime. Load the latest version first.")
            {
                Details = new Dictionary<string, object?> { ["currentVersion"] = draft.Version },
            };
        }
        var snapshot = await settings.GetAsync(cancellationToken);
        var reuses = draft.SourceSubmissionId is not null;
        var route = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(actor.Role, snapshot, reuses));
        var evaluation = await evaluator.EvaluateAsync(Proposals.FromJson(draft.Proposal), OutcomeOf(route), new EvaluationOptions(Bases: DraftService.BasesOf(draft), Resolutions: resolutions, ProfileContext: draft.ProfileId, AuthorId: actor.MemberId), cancellationToken);
        evaluation = flagClaims
            ? await WithClaimsAsync(actor, evaluation, cancellationToken)
            : await conflictClaims.DescribeAsync(evaluation, cancellationToken);
        (route, evaluation) = FinalRoute(evaluation, actor.Role, snapshot, reuses);
        var token = evaluation.Errors.Count == 0
            ? TokenProtector.Protect(TokenPayload(draft.Id, draft.Version, actor.MemberId, evaluation.ComparisonDigest()))
            : null;
        return await WithRouteAsync(ViewOf(evaluation, token), route, actor.MemberId, cancellationToken);
    }

    /// <summary>
    /// Previews a proposal that is not stored as a draft, for clients that preview without saving. When nothing blocks
    /// it, the token binds the member and the comparison, so a submission that sends it fails once either changed.
    /// </summary>
    public async Task<PreviewView> PreviewAsync(
        Actor actor, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken, IReadOnlyList<MergeResolution>? resolutions = null, bool flagClaims = true)
    {
        actor.Require(Permission.ContributeChanges);
        var snapshot = await settings.GetAsync(cancellationToken);
        var route = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(actor.Role, snapshot, reusesWork: false));
        var evaluation = await evaluator.EvaluateAsync(Proposals.Parse(items), OutcomeOf(route), new EvaluationOptions(Resolutions: resolutions, AuthorId: actor.MemberId), cancellationToken);
        evaluation = flagClaims
            ? await WithClaimsAsync(actor, evaluation, cancellationToken)
            : await conflictClaims.DescribeAsync(evaluation, cancellationToken);
        (route, evaluation) = FinalRoute(evaluation, actor.Role, snapshot, reusesWork: false);
        var token = evaluation.Errors.Count == 0
            ? TokenProtector.Protect(ProposalPayload(actor.MemberId, evaluation.ComparisonDigest()))
            : null;
        return await WithRouteAsync(ViewOf(evaluation, token), route, actor.MemberId, cancellationToken);
    }

    /// <summary>Submits a draft. With <paramref name="requirePreview"/> the token of a current preview is mandatory.</summary>
    public async Task<SubmitResult> SubmitDraftAsync(
        Actor actor, Guid draftId, int? version, string? previewToken, bool requirePreview, CancellationToken cancellationToken,
        IReadOnlyList<MergeResolution>? resolutions = null)
    {
        DraftService.RequireContributor(actor);
        var draft = await drafts.LoadOwnAsync(actor, draftId, cancellationToken);
        if (version != draft.Version)
        {
            throw PreviewOutdated();
        }
        string? expectedDigest = null;
        if (requirePreview || previewToken is not null)
        {
            expectedDigest = ReadToken(previewToken, TokenPayload(draft.Id, draft.Version, actor.MemberId, "")) ?? throw PreviewOutdated();
        }
        return await ClaimingConflictsAsync(actor, () => SubmitAsync(actor, Proposals.FromJson(draft.Proposal), draft, expectedDigest, cancellationToken, resolutions: resolutions), cancellationToken);
    }

    /// <summary>
    /// Submits a proposal without a draft, with all the usual checks. A token from <see cref="PreviewAsync"/> is
    /// optional; when sent, the submission fails unless the comparison is still the one the member previewed.
    /// </summary>
    public async Task<SubmitResult> SubmitProposalAsync(
        Actor actor, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken,
        IReadOnlyList<MergeResolution>? resolutions = null, string? previewToken = null)
    {
        actor.Require(Permission.ContributeChanges);
        var proposal = Proposals.Parse(items);
        var expectedDigest = previewToken is null ? null : ReadToken(previewToken, ProposalPayload(actor.MemberId, "")) ?? throw PreviewOutdated();
        return await ClaimingConflictsAsync(actor, () => SubmitAsync(actor, proposal, null, expectedDigest, cancellationToken, resolutions: resolutions, permissions: ProposePermissions), cancellationToken);
    }

    /// <summary>Previews a revision of the author's open submission and returns a token bound to its current revision.</summary>
    public async Task<PreviewView> PreviewRevisionAsync(
        Actor actor, Guid submissionId, int? revision, IReadOnlyList<ProposalItemInput?>? items, CancellationToken cancellationToken,
        IReadOnlyList<MergeResolution>? resolutions = null, bool flagClaims = true)
    {
        DraftService.RequireContributor(actor);
        var submission = await LoadOwnOpenAsync(actor, submissionId, revision, cancellationToken);
        var evaluation = await evaluator.EvaluateAsync(Proposals.Parse(items), ProposalOutcomes.SubmitForReview, new EvaluationOptions(Submission: submission.Id, Resolutions: resolutions), cancellationToken);
        evaluation = flagClaims
            ? await WithClaimsAsync(actor, evaluation, cancellationToken)
            : await conflictClaims.DescribeAsync(evaluation, cancellationToken);
        var token = evaluation.Errors.Count == 0
            ? TokenProtector.Protect(RevisionPayload(submission.Id, submission.CurrentRevision, actor.MemberId, evaluation.ComparisonDigest()))
            : null;
        var route = ReviewPolicy.Decide(ReviewPolicyService.QueuedInput(
            submission, actor.Role, await settings.GetAsync(cancellationToken), authorRestricted: false, evaluation.HasPotentialDuplicates,
            actionKinds: evaluation.ActionKinds));
        return await WithRouteAsync(ViewOf(evaluation, token), route, actor.MemberId, cancellationToken);
    }

    /// <summary>
    /// Revises the author's open submission. The revision passes the same checks as a new submission, gets its own
    /// timestamp, and moves the locks to exactly the records it edits; a lock held elsewhere leaves it unapplied.
    /// Two racing revisions serialize on the submission row, and the second fails with <c>stale_revision</c>.
    /// </summary>
    public Task<SubmitResult> ReviseAsync(
        Actor actor, Guid submissionId, int? revision, IReadOnlyList<ProposalItemInput?>? items, string? previewToken, bool requirePreview,
        CancellationToken cancellationToken, IReadOnlyList<MergeResolution>? resolutions = null) =>
        ClaimingConflictsAsync(actor, () => ReviseCoreAsync(actor, submissionId, revision, items, previewToken, requirePreview, cancellationToken, resolutions), cancellationToken);

    /// <summary>
    /// A preview's <c>hash_conflict</c> issues are explicit claims of another video's OSHash: they are flagged for
    /// reviewers like a standalone addition, and each issue names the claim and the holding match (decision record 0032).
    /// </summary>
    private async Task<EvaluatedProposal> WithClaimsAsync(Actor actor, EvaluatedProposal evaluation, CancellationToken cancellationToken)
    {
        var flagged = (await conflictClaims.FlagProposalAsync(actor, evaluation.Errors, cancellationToken))
            .ToDictionary(f => (f.Ref, f.Field));
        return flagged.Count == 0
            ? evaluation
            : evaluation with
            {
                Errors = [.. evaluation.Errors.Select(e => e.Code == ProposalEvaluator.HashConflict && flagged.TryGetValue((e.Ref, e.Field), out var claim) ? claim : e)],
            };
    }

    /// <summary>
    /// Runs a submission or revision. When it is refused because it carries another video's OSHash, its transaction has
    /// already rolled back, so nothing else of it stays (a submitted draft, for example, is kept); the claims are then
    /// flagged for reviewers and the refusal names them (decision record 0032).
    /// </summary>
    private async Task<SubmitResult> ClaimingConflictsAsync(Actor actor, Func<Task<SubmitResult>> submit, CancellationToken cancellationToken)
    {
        try
        {
            return await submit();
        }
        catch (HashModeration.ProposalHashConflictException refusal) when (refusal.Conflicts.Count > 0)
        {
            db.ChangeTracker.Clear();
            throw await conflictClaims.ConflictOfProposalAsync(actor, refusal, cancellationToken);
        }
    }

    private async Task<SubmitResult> ReviseCoreAsync(
        Actor actor, Guid submissionId, int? revision, IReadOnlyList<ProposalItemInput?>? items, string? previewToken, bool requirePreview,
        CancellationToken cancellationToken, IReadOnlyList<MergeResolution>? resolutions)
    {
        DraftService.RequireContributor(actor);
        var proposal = Proposals.Parse(items);
        string? expectedDigest = null;
        if (requirePreview || previewToken is not null)
        {
            expectedDigest = ReadToken(previewToken, RevisionPayload(submissionId, revision ?? 0, actor.MemberId, "")) ?? throw PreviewOutdated();
        }
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        var (current, _) = await guard.LockAsync(actor, Permissions, cancellationToken);
        var imageUsage = await images.UsageAsync(actor.MemberId, cancellationToken);
        var snapshot = await policy.ReadSettingsAsync(cancellationToken);
        var submission = await closer.LockAsync(submissionId, cancellationToken);
        if (submission is null || submission.AuthorId != actor.MemberId)
        {
            throw SubmissionViews.NotFound();
        }
        RequireOpenRevision(submission, revision);

        var held = await db.Set<RecordLockEntity>().AsNoTracking().Where(l => l.SubmissionId == submission.Id).Select(l => l.RecordId).ToListAsync(cancellationToken);
        var editIds = EditIds(proposal);
        await locks.LockRowsAsync(editIds.Concat(held), cancellationToken);
        var evaluation = await evaluator.EvaluateAsync(proposal, ProposalOutcomes.SubmitForReview, new EvaluationOptions(Submission: submission.Id, Resolutions: resolutions), cancellationToken);
        evaluation.ThrowIfInvalid();
        if (expectedDigest is not null && evaluation.ComparisonDigest() != expectedDigest)
        {
            throw PreviewOutdated();
        }

        submission.CurrentRevision += 1;
        submission.UpdatedAt = now;
        submission.HasPotentialDuplicates = evaluation.HasPotentialDuplicates;
        // The new revision passed every check against the current catalog, so earlier findings no longer apply; a
        // sticky requirement for manual review stays.
        submission.ReviewIssues = null;
        var resubmission = submission.Phase == SubmissionPhases.AwaitingCorrections;
        if (resubmission)
        {
            // Resubmitting cancels both correction timers; the reviewer who requested changes is preferred next.
            submission.Phase = SubmissionPhases.AwaitingReview;
            submission.CorrectionRemindAt = null;
            submission.CorrectionCloseAt = null;
            submission.PreferredReviewerId = submission.ChangesRequestedBy;
            await timers.CancelCorrectionsAsync(submission.Id, cancellationToken);
        }
        db.Add(RevisionOf(submission.Id, submission.CurrentRevision, evaluation, now, actor));
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.Revised, submission.CurrentRevision);
        await db.SaveChangesAsync(cancellationToken);
        await images.EnsureWithinBudgetAsync(actor.MemberId, imageUsage, cancellationToken);
        await db.Set<ReviewPresenceEntity>().Where(p => p.SubmissionId == submission.Id).ExecuteDeleteAsync(cancellationToken);
        await closer.ClaimNamesAsync(submission.Id, evaluation, await CurrentDocumentsAsync(editIds, cancellationToken), cancellationToken);
        await claims.ClaimForSubmissionAsync(submission.Id, evaluation, cancellationToken);
        await locks.SetAsync(submission.Id, editIds, cancellationToken);
        await requestClaims.SetAsync(submission.Id, evaluation.NormalizedItems, cancellationToken);
        var route = ReviewPolicy.Decide(ReviewPolicyService.QueuedInput(
            submission, current.Role, snapshot, authorRestricted: false, evaluation.HasPotentialDuplicates, actionKinds: evaluation.ActionKinds));
        await policy.ApplyAcceptedRouteAsync(submission, route, cancellationToken);
        await policy.NotifyReviewersAsync(submission, revised: true, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SubmitResult("revised", submission.Id, Revision: submission.CurrentRevision);
    }

    /// <summary>
    /// Withdraws the author's open submission: releases all locks, leaves the catalog unchanged, and keeps the work.
    /// With <paramref name="revision"/> it withdraws only that revision; a newer one is a <c>stale_revision</c> conflict.
    /// </summary>
    public async Task<SubmissionItem> WithdrawAsync(Actor actor, Guid submissionId, CancellationToken cancellationToken, int? revision = null)
    {
        DraftService.RequireAuthor(actor);
        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, AuthorPermissions, cancellationToken);
        var submission = await closer.LockAsync(submissionId, cancellationToken);
        if (submission is null || submission.AuthorId != actor.MemberId)
        {
            throw SubmissionViews.NotFound();
        }
        RequireOpenRevision(submission, revision);
        await closer.CloseAsync(submission.Id, SubmissionStatuses.Withdrawn, CloseReasons.Withdrawn, null, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var stored = await db.Set<SubmissionEntity>().AsNoTracking().SingleAsync(s => s.Id == submissionId, cancellationToken);
        return (await SubmissionViews.LoadAsync(db, members, [stored], cancellationToken)).Item(stored);
    }

    public async Task<LimitsView> GetLimitsAsync(Actor actor, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var snapshot = await settings.GetAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var open = await db.Set<SubmissionEntity>().CountAsync(s => s.AuthorId == actor.MemberId && s.Status == SubmissionStatuses.Pending, cancellationToken);
        var draftCount = await db.Set<DraftEntity>().CountAsync(d => d.AuthorId == actor.MemberId && d.ExpiresAt > now, cancellationToken);
        return new LimitsView(
            new LimitUsage(WorkLimits.OpenSubmissions, snapshot.Get(ShareSettings.MaxOpenSubmissions), open),
            new LimitUsage(WorkLimits.Drafts, WorkLimits.MaxDrafts, draftCount),
            new LimitUsage(WorkLimits.RecordsPerSubmission, CatalogLimits.MaxProposalItems, 0),
            new LimitUsage(WorkLimits.UnpublishedImages, WorkLimits.UnpublishedImageBudgetBytes, await images.UsageAsync(actor.MemberId, cancellationToken)));
    }

    /// <summary>
    /// The author's retained submissions, newest first. <paramref name="after"/> continues a list after the submission
    /// with that submission time and ID, for clients that page through it.
    /// </summary>
    public async Task<SubmissionList> ListOwnAsync(
        Actor actor, string? status, CancellationToken cancellationToken, (DateTimeOffset SubmittedAt, Guid Id)? after = null, int limit = 500,
        IReadOnlyCollection<Guid>? ids = null, int? webPage = null, string? section = null)
    {
        DraftService.RequireAuthor(actor);
        if (!string.IsNullOrEmpty(status) && !SubmissionStatuses.IsKnown(status))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_status", "Filter by pending, approved, rejected, withdrawn, or closed.");
        }
        var now = clock.GetUtcNow();
        var query = db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.AuthorId == actor.MemberId && (s.RetainedUntil == null || s.RetainedUntil > now));
        if (!string.IsNullOrEmpty(status))
        {
            query = query.Where(s => s.Status == status);
        }
        if (ids is not null)
        {
            var wanted = ids.ToArray();
            query = query.Where(s => wanted.Contains(s.Id));
        }
        if (after is { } position)
        {
            query = query.Where(s => s.SubmittedAt < position.SubmittedAt || (s.SubmittedAt == position.SubmittedAt && s.Id.CompareTo(position.Id) < 0));
        }
        var changes = 0;
        var pending = 0;
        var total = 0;
        if (webPage is { } page)
        {
            var open = query.Where(s => s.Status == SubmissionStatuses.Pending);
            var corrections = open.Where(s => s.Phase == SubmissionPhases.AwaitingCorrections);
            changes = await corrections.CountAsync(cancellationToken);
            pending = await open.CountAsync(cancellationToken) - changes;
            query = section switch
            {
                "changes" => corrections,
                "pending" => open.Where(s => s.Phase != SubmissionPhases.AwaitingCorrections),
                "history" => query.Where(s => s.Status != SubmissionStatuses.Pending),
                _ => query,
            };
            total = await query.CountAsync(cancellationToken);
            var ordered = section == "history" ? query.OrderByDescending(s => s.DecidedAt ?? s.SubmittedAt) : query.OrderByDescending(s => s.SubmittedAt);
            query = ordered.ThenByDescending(s => s.Id).Batch(page);
        }
        else
        {
            query = query.OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id).Take(Math.Clamp(limit, 1, 500));
        }
        var submissions = await query.ToListAsync(cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, members, submissions, cancellationToken);
        var redactor = await redaction.ForAsync([], [], cancellationToken);
        return new SubmissionList([.. submissions.Select(s => views.Item(s) with
        {
            ChangesRequestedReason = s.Status == SubmissionStatuses.Pending && s.Phase == SubmissionPhases.AwaitingCorrections ? s.ChangesRequestedReason : null,
        }).Select(i => i with
        {
            Records = [.. i.Records.Select(r => r with { Title = redactor.Title(r.RecordId ?? r.Ref, r.Title) })],
        })], webPage is null ? submissions.Count : total, changes, pending);
    }

    public async Task<SubmissionDetail> GetOwnAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        DraftService.RequireAuthor(actor);
        var submission = await LoadOwnRetainedAsync(actor, id, cancellationToken);
        var views = await SubmissionViews.LoadAsync(db, members, [submission], cancellationToken, extraMembers: [submission.ChangesRequestedBy]);
        var item = views.Item(submission);
        // Content hidden after a report stays stored in the proposal but leaves the author's view (decision record 0021).
        var proposal = views.Proposal(submission);
        var comparison = views.StoredComparison(submission);
        var redactor = await redaction.ForAsync(proposal, comparison, cancellationToken);
        return new SubmissionDetail(item.Id, item.Status, item.Revision, item.SubmittedAt, item.DecidedAt,
            [.. item.Records.Select(r => r with { Title = redactor.Title(r.RecordId ?? r.Ref, r.Title) })], item.Decision,
            [.. comparison.Select(redactor.Record)],
            [.. proposal.Select(redactor.Item).Select(Proposals.ItemToJson)],
            [.. views.Duplicates(submission).Select(d => d.ForAuthor())],
            await views.RevisionsAsync(db, submission, cancellationToken),
            submission.ClosedReason,
            submission.Phase,
            item.ReviewReason,
            submission.AutoApproveAt,
            ReviewQueueService.ChangesRequestedOf(submission, views),
            submission.CorrectionRemindAt,
            submission.CorrectionCloseAt,
            OpenSubmissionRecheck.ViewOf(submission),
            submission.RetainedUntil,
            await evaluator.LinkedNamesAsync(proposal, cancellationToken));
    }

    /// <summary>The author's submission while it is retained; expired work is gone even before cleanup runs.</summary>
    public async Task<SubmissionEntity> LoadOwnRetainedAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var submission = await db.Set<SubmissionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id && s.AuthorId == actor.MemberId, cancellationToken);
        return submission is null || Retention.IsExpired(submission.RetainedUntil, now) ? throw SubmissionViews.NotFound() : submission;
    }

    /// <summary>
    /// Copies a rejected, closed, or withdrawn submission into a new private draft during its retention period. The
    /// draft reserves nothing; submitting it validates against the current catalog, acquires the locks, and needs a
    /// manual decision. The original submission keeps its decision and comments.
    /// </summary>
    public async Task<DraftView> CopyToDraftAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        DraftService.RequireAuthor(actor);
        var submission = await LoadOwnRetainedAsync(actor, id, cancellationToken);
        if (submission.Status is not (SubmissionStatuses.Rejected or SubmissionStatuses.Closed or SubmissionStatuses.Withdrawn))
        {
            throw new MetashareException(ErrorKind.Conflict, "submission_not_reusable",
                "Only a rejected, closed, or withdrawn submission can be copied into a new draft.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status },
            };
        }
        var views = await SubmissionViews.LoadAsync(db, members, [submission], cancellationToken);
        var proposal = views.Proposal(submission);
        // An edit of a record that is archived now becomes a reactivation request with the same changes, so closed work
        // can be reused while the record stays archived (vision: archiving closes open edits). Reactivating never
        // reopens the closed submission; the copy is new work that needs a manual decision.
        var editIds = proposal.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).ToArray();
        var archived = editIds.Length == 0
            ? []
            : (await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => editIds.Contains(r.Id) && r.State == RecordStates.Archived)
                .Select(r => r.Id).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var items = proposal.Select(i => new ProposalItemInput(
            i.Ref, i.Type.ToWire(), (archived.Contains(i.Ref) ? ProposalAction.Reactivate : i.Action).ToWire(), i.BaseRevision, i.Document.DeepClone().AsObject(),
            i.Versions?.DeepClone().AsArray(), i.Explanation, i.RemovedVersions?.DeepClone().AsArray(), i.VersionCorrections?.DeepClone().AsArray())).ToList();
        var context = await db.Set<SubmissionRevisionEntity>().AsNoTracking()
            .Where(r => r.SubmissionId == submission.Id && r.Revision == submission.CurrentRevision)
            .Select(r => new { r.ProfileId, r.ProfileRevision }).SingleAsync(cancellationToken);
        return await drafts.CreateCopyAsync(actor, items, submission.Id,
            context.ProfileId is { } profileId ? (profileId, context.ProfileRevision) : null, cancellationToken);
    }

    private static string OutcomeOf(ReviewRoute route) =>
        route.Kind == ReviewRouteKind.PublishDirectly ? ProposalOutcomes.PublishNow : ProposalOutcomes.SubmitForReview;

    /// <summary>
    /// The route of a new proposal after its evaluation: potential duplicates can rule out the timer, and actions that
    /// need a decision, such as removing a video's last valid version, a reactivation, or an archival or reassignment
    /// request, rule out direct publication. The
    /// evaluation's outcome follows the final route, so the preview digest matches what submission will do.
    /// </summary>
    private static (ReviewRoute Route, EvaluatedProposal Evaluation) FinalRoute(
        EvaluatedProposal evaluation, Role role, ShareSettingsSnapshot snapshot, bool reusesWork)
    {
        var final = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(role, snapshot, reusesWork, evaluation.HasPotentialDuplicates, evaluation.ActionKinds));
        return (final, evaluation with { Outcome = OutcomeOf(final) });
    }

    /// <summary>Adds the route and, when a manual decision has nobody to make it, a warning that offers to keep a draft.</summary>
    private async Task<PreviewView> WithRouteAsync(PreviewView view, ReviewRoute route, Guid authorId, CancellationToken cancellationToken)
    {
        var noReviewer = route.IsManual && (await policy.EligibleReviewersAsync(authorId, cancellationToken)).Count == 0;
        var warnings = noReviewer
            ? [.. view.Warnings, new PreviewIssue(NoEligibleReviewer,
                "No other Moderator or Administrator can review this submission right now. It will stay pending until an Administrator appoints a reviewer. You can keep it as a draft instead.")]
            : view.Warnings;
        return view with
        {
            Warnings = warnings,
            Review = new ReviewRouteView(route.Wire, route.Reason, route.WaitingPeriod is { } period ? (int)period.TotalHours : null, noReviewer),
        };
    }

    /// <summary>
    /// Previews proposal items that a feature built rather than a member typed, such as the restoration of a revision,
    /// with the same route and evaluation as any other proposal. Returns the preview without a token and the comparison
    /// digest when nothing blocks the proposal, for the caller to bind into its own token.
    /// </summary>
    public async Task<(PreviewView View, string? Digest)> PreviewItemsAsync(Actor actor, IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        var snapshot = await settings.GetAsync(cancellationToken);
        var route = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(actor.Role, snapshot, reusesWork: false));
        var evaluation = await evaluator.EvaluateAsync(items, OutcomeOf(route), null, cancellationToken);
        (route, evaluation) = FinalRoute(evaluation, actor.Role, snapshot, reusesWork: false);
        var view = await WithRouteAsync(ViewOf(evaluation, null), route, actor.MemberId, cancellationToken);
        return (view, evaluation.Errors.Count == 0 ? evaluation.ComparisonDigest() : null);
    }

    /// <summary>
    /// Submits proposal items that a feature built, through exactly the path of a member's submission: the locked member
    /// row and settings decide between direct publication and review, and locks, validation, limits, and the digest of
    /// the confirmed preview are checked in the transaction. <paramref name="check"/> runs right after the member row is
    /// locked, with the locked actor, for checks the feature must repeat inside the transaction.
    /// </summary>
    public Task<SubmitResult> SubmitItemsAsync(
        Actor actor, IReadOnlyList<ProposalItem> items, string? expectedDigest, Func<Actor, CancellationToken, Task>? check, CancellationToken cancellationToken)
    {
        DraftService.RequireContributor(actor);
        return SubmitAsync(actor, items, null, expectedDigest, cancellationToken, check);
    }

    private async Task<SubmitResult> SubmitAsync(
        Actor actor, IReadOnlyList<ProposalItem> items, DraftEntity? draft, string? expectedDigest, CancellationToken cancellationToken,
        Func<Actor, CancellationToken, Task>? check = null, IReadOnlyList<MergeResolution>? resolutions = null, Permission[]? permissions = null)
    {
        var now = clock.GetUtcNow();
        var options = new EvaluationOptions(
            Bases: draft is null ? null : DraftService.BasesOf(draft), Resolutions: resolutions, ProfileContext: draft?.ProfileId, AuthorId: actor.MemberId);

        await using var transaction = await db.BeginOrJoinTransactionAsync(cancellationToken);
        // The outcome comes from the locked member row and settings read inside the transaction, so a demotion or a
        // change of the direct publication setting either applies to this submission or waits for it.
        var (current, member) = await guard.LockAsync(actor, permissions ?? Permissions, cancellationToken);
        if (check is not null)
        {
            await check(current, cancellationToken);
        }
        var imageUsage = await images.UsageAsync(actor.MemberId, cancellationToken);
        var snapshot = await policy.ReadSettingsAsync(cancellationToken);
        var reuses = draft?.SourceSubmissionId is not null;
        // Reactivations, archival requests, and reassignment requests always need a manual decision, whatever the role.
        var route = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(current.Role, snapshot, reuses, actionKinds: ReviewActionKinds.ForItems(items)));
        var outcome = OutcomeOf(route);
        if (draft is not null)
        {
            // Deleting the draft first serializes concurrent submissions of the same draft version.
            var removed = await db.Set<DraftEntity>()
                .Where(d => d.Id == draft.Id && d.AuthorId == actor.MemberId && d.Version == draft.Version && d.ExpiresAt > now)
                .ExecuteDeleteAsync(cancellationToken);
            if (removed == 0)
            {
                throw PreviewOutdated();
            }
            await timers.CancelAsync(SubmissionTimers.Subject(draft.Id), [SubmissionTimers.DraftReminder, SubmissionTimers.DraftDeletion], cancellationToken);
        }

        if (outcome == ProposalOutcomes.PublishNow
            && (items.Any(i => i.RemovedVersions is { Count: > 0 }) || !RolePermissions.Has(current.Role, Permission.ModerateCatalog)))
        {
            // Deleting versions can remove a video's last valid version, which only a Moderator or Administrator may
            // carry out directly, and a Trusted Contributor's potential duplicate needs a manual decision, also when
            // it is explained. Evaluate under the row locks first; such a proposal goes to manual review instead.
            await locks.LockRowsAsync(EditIds(items), cancellationToken);
            var early = await evaluator.EvaluateAsync(items, outcome, options, cancellationToken);
            route = ReviewPolicy.Decide(ReviewPolicyService.NewProposalInput(current.Role, snapshot, reuses, early.HasPotentialDuplicates, early.ActionKinds));
            outcome = OutcomeOf(route);
        }

        if (outcome == ProposalOutcomes.PublishNow)
        {
            var digestCheck = expectedDigest;
            var ids = await publication.PublishAsync(items, outcome, new PublicationAttribution(RevisionKinds.Direct, actor.MemberId, AuthorRole: member.Role),
                evaluation =>
                {
                    if (digestCheck is not null && evaluation.ComparisonDigest() != digestCheck)
                    {
                        throw PreviewOutdated();
                    }
                },
                cancellationToken, options);
            await transaction.CommitAsync(cancellationToken);
            return new SubmitResult("published", RecordIds: ids);
        }

        // Limits on unpublished work. The member row lock serializes the author's concurrent submissions.
        var maximum = snapshot.Get(ShareSettings.MaxOpenSubmissions);
        var open = await db.Set<SubmissionEntity>().CountAsync(s => s.AuthorId == actor.MemberId && s.Status == SubmissionStatuses.Pending, cancellationToken);
        if (open >= maximum)
        {
            throw WorkLimits.Exceeded(WorkLimits.OpenSubmissions, maximum, open);
        }

        var editIds = EditIds(items);
        await locks.LockRowsAsync(editIds, cancellationToken);
        var evaluation = await evaluator.EvaluateAsync(items, outcome, options, cancellationToken);
        evaluation.ThrowIfInvalid();
        if (expectedDigest is not null && evaluation.ComparisonDigest() != expectedDigest)
        {
            throw PreviewOutdated();
        }

        var submission = new SubmissionEntity
        {
            Id = Guid.CreateVersion7(now),
            AuthorId = actor.MemberId,
            AuthorRole = member.Role,
            Status = SubmissionStatuses.Pending,
            CurrentRevision = 1,
            SubmittedAt = now,
            UpdatedAt = now,
            HasPotentialDuplicates = evaluation.HasPotentialDuplicates,
            ReusesSubmissionId = draft?.SourceSubmissionId,
            ManualReviewRequirement = reuses ? ReviewReasons.ResubmittedWork : null,
        };
        db.Add(submission);
        await db.SaveChangesAsync(cancellationToken);
        db.Add(RevisionOf(submission.Id, 1, evaluation, now, actor));
        events.Record(submission.AuthorId, submission.Id, SubmissionEventKinds.Submitted, 1);
        await db.SaveChangesAsync(cancellationToken);
        await images.EnsureWithinBudgetAsync(actor.MemberId, imageUsage, cancellationToken);
        await closer.ClaimNamesAsync(submission.Id, evaluation, await CurrentDocumentsAsync(editIds, cancellationToken), cancellationToken);
        // External IDs are claimed together with the locks: all or none, decided by the primary key under concurrency.
        await claims.ClaimForSubmissionAsync(submission.Id, evaluation, cancellationToken);

        // All locks are acquired together or not at all. The record rows are locked above, so a competing submission
        // waits and then sees these locks; the primary key on record_locks is the last line of defense.
        await locks.SetAsync(submission.Id, editIds, cancellationToken);
        // One open archival request per record and one open reassignment request per reserved OSHash.
        await requestClaims.SetAsync(submission.Id, evaluation.NormalizedItems, cancellationToken);
        var queued = ReviewPolicy.Decide(ReviewPolicyService.QueuedInput(
            submission, current.Role, snapshot, authorRestricted: false, evaluation.HasPotentialDuplicates, actionKinds: evaluation.ActionKinds));
        await policy.ApplyAcceptedRouteAsync(submission, queued, cancellationToken);
        await policy.NotifyReviewersAsync(submission, revised: false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SubmitResult("submitted", SubmissionId: submission.Id, Revision: 1);
    }

    private static SubmissionRevisionEntity RevisionOf(Guid submissionId, int revision, EvaluatedProposal evaluation, DateTimeOffset now, Actor actor) => new()
    {
        Source = actor.Channel == AccessChannel.ApiKey ? "api" : "web",
        SubmissionId = submissionId,
        Revision = revision,
        Proposal = Proposals.ToJson(evaluation.NormalizedItems).ToJsonString(),
        Comparison = JsonSerializer.Serialize(evaluation.Records, EvaluatedProposal.JsonOptions),
        Duplicates = JsonSerializer.Serialize(evaluation.Duplicates, EvaluatedProposal.JsonOptions),
        CreatedAt = now,
        ProfileId = evaluation.ProfileId,
        ProfileRevision = evaluation.ProfileRevision,
    };

    /// <summary>The records a submission locks: those it edits or reactivates. Archival and reassignment requests lock nothing.</summary>
    private static string[] EditIds(IReadOnlyList<ProposalItem> items) =>
        [.. items.Where(i => i.Action.LocksRecord()).Select(i => i.Ref).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private async Task<Dictionary<string, RecordDocument>> CurrentDocumentsAsync(string[] ids, CancellationToken cancellationToken) =>
        (await db.Set<RecordEntity>().AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id, r => RecordDocuments.Deserialize(RecordTypes.Parse(r.Type), r.Document), StringComparer.Ordinal);

    private async Task<SubmissionEntity> LoadOwnOpenAsync(Actor actor, Guid submissionId, int? revision, CancellationToken cancellationToken)
    {
        var submission = await db.Set<SubmissionEntity>().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == submissionId && s.AuthorId == actor.MemberId, cancellationToken)
            ?? throw SubmissionViews.NotFound();
        RequireOpenRevision(submission, revision);
        return submission;
    }

    private static void RequireOpenRevision(SubmissionEntity submission, int? revision)
    {
        if (submission.Status != SubmissionStatuses.Pending)
        {
            throw new MetashareException(ErrorKind.Conflict, "submission_not_open", $"This submission was already {submission.Status}. It can no longer be changed.")
            {
                Details = new Dictionary<string, object?> { ["status"] = submission.Status },
            };
        }
        if (revision is not null && revision != submission.CurrentRevision)
        {
            throw new MetashareException(ErrorKind.Conflict, "stale_revision", "This submission has a newer revision. Load it before revising again.")
            {
                Details = new Dictionary<string, object?> { ["currentRevision"] = submission.CurrentRevision },
            };
        }
    }

    private static PreviewView ViewOf(EvaluatedProposal evaluation, string? token) => new(
        token, evaluation.Outcome, evaluation.Records, evaluation.Warnings, evaluation.Errors,
        evaluation.Conflicts, [.. evaluation.Duplicates.Select(d => d.ForAuthor())], evaluation.LinkedRecords,
        Profile: new ProfileContextView(evaluation.ProfileId, evaluation.ProfileRevision),
        Improvements: evaluation.Improvements ?? []);

    private static string TokenPayload(Guid draftId, int version, Guid memberId, string digest) =>
        $"{draftId:N}|{version}|{memberId:N}|{digest}";

    private static string ProposalPayload(Guid memberId, string digest) => $"prop:{memberId:N}|{digest}";

    private static string RevisionPayload(Guid submissionId, int revision, Guid memberId, string digest) =>
        $"rev:{submissionId:N}|{revision}|{memberId:N}|{digest}";

    /// <summary>The comparison digest of a valid token with the expected prefix, or null.</summary>
    private string? ReadToken(string? token, string prefix)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096)
        {
            return null;
        }
        try
        {
            var payload = TokenProtector.Unprotect(token);
            return payload.StartsWith(prefix, StringComparison.Ordinal) ? payload[prefix.Length..] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static MetashareException PreviewOutdated() =>
        new(ErrorKind.Conflict, "preview_outdated", "The proposal or the catalog changed since the preview. Preview the proposal again and confirm it.");
}

/// <summary>
/// The 1 GB budget for optimized images in a member's drafts and unpublished submissions (decision record 0017). It
/// counts each distinct stored file once, with its thumbnail, across the member's fresh uploads, drafts, and the
/// current revision of each pending submission, and leaves out files a record already uses. References follow the
/// stored documents through database triggers, so callers measure before a write and check after it inside the same
/// transaction: a write that grows usage beyond the budget fails and rolls back, while one that shrinks or keeps usage
/// always passes. The member row lock of the write serializes a member's concurrent writes.
/// </summary>
public sealed class UnpublishedImageUsage(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>The images held by the member's fresh uploads, drafts, and unpublished submissions.</summary>
    public async Task<IReadOnlyList<HeldImage>> HeldAsync(Guid memberId, CancellationToken cancellationToken) =>
        await db.QueryAsync("""
            SELECT DISTINCT f.sha256, f.byte_size::bigint + coalesce(f.thumbnail_size, 0)
            FROM image_references r
            JOIN image_uses u ON u.id = r.use_id
            JOIN image_files f ON f.sha256 = u.file_sha256
            LEFT JOIN drafts d ON d.id = r.draft_id
            LEFT JOIN submissions s ON s.id = r.submission_id
            WHERE u.purpose <> 'profile'
              AND ((r.holder_kind = 'upload' AND r.member_id = @member AND r.expires_at > @now)
                OR (r.holder_kind = 'draft' AND d.author_id = @member AND d.expires_at > @now)
                OR (r.holder_kind = 'submission' AND s.author_id = @member AND s.status = 'pending' AND r.submission_revision = s.current_revision))
              AND NOT EXISTS (SELECT 1 FROM image_references p JOIN image_uses pu ON pu.id = p.use_id
                              WHERE pu.file_sha256 = f.sha256 AND p.holder_kind = 'record')
            """, r => new HeldImage(r.GetString(0), r.GetInt64(1)), cancellationToken,
            RawSql.Param("member", memberId), RawSql.Param("now", clock.GetUtcNow()));

    public async Task<long> UsageAsync(Guid memberId, CancellationToken cancellationToken) =>
        UnpublishedImageAccounting.Usage(await HeldAsync(memberId, cancellationToken));

    /// <summary>Refuses new images that would exceed the budget, naming the limit and usage.</summary>
    public async Task EnsureCapacityAsync(Guid memberId, IReadOnlyCollection<HeldImage> adding, CancellationToken cancellationToken) =>
        UnpublishedImageAccounting.EnsureCapacity(await HeldAsync(memberId, cancellationToken), adding);

    /// <summary>
    /// After a write in the caller's transaction: refuses it when usage now exceeds the budget and grew compared with
    /// <paramref name="before"/>, the usage measured before the write.
    /// </summary>
    public async Task EnsureWithinBudgetAsync(Guid memberId, long before, CancellationToken cancellationToken)
    {
        var after = await UsageAsync(memberId, cancellationToken);
        if (after > WorkLimits.UnpublishedImageBudgetBytes && after > before)
        {
            throw WorkLimits.Exceeded(WorkLimits.UnpublishedImages, WorkLimits.UnpublishedImageBudgetBytes, before);
        }
    }

    /// <summary>
    /// Releases the image references of deleted unpublished work. Deleting a draft or submission removes its
    /// references through foreign keys, and the stored files then follow the delayed deletion rule, so nothing is left
    /// to do here; the hook stays for callers that delete work.
    /// </summary>
    public Task ReleaseAsync(Guid memberId, string ownerKind, Guid ownerId, CancellationToken cancellationToken)
    {
        _ = (memberId, ownerKind, ownerId);
        return Task.CompletedTask;
    }
}
