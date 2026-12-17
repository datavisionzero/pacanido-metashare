using Metashare.Core.Catalog;
using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Contributions;

/// <summary><paramref name="ReplaceDraftId"/> discards that draft of the author in the same step, after the client's confirmation.</summary>
public sealed record CreateDraftRequest(IReadOnlyList<ProposalItemInput?>? Items, Guid? ReplaceDraftId = null);

public sealed record UpdateDraftRequest(int? Version, IReadOnlyList<ProposalItemInput?>? Items);

public sealed record DraftVersionRequest(int? Version);

public sealed record SubmitDraftRequest(int? Version, string? PreviewToken);

/// <summary>The editor's base items (as last loaded or saved), its local items, and optional resolutions.</summary>
public sealed record MergeDraftRequest(IReadOnlyList<ProposalItemInput?>? BaseItems, IReadOnlyList<ProposalItemInput?>? Items, IReadOnlyList<MergeResolution>? Resolutions);

public sealed record ResolveDraftRequest(int? Version, IReadOnlyList<MergeResolution>? Resolutions);

public sealed record PreviewRevisionRequest(int? Revision, IReadOnlyList<ProposalItemInput?>? Items);

public sealed record ReviseRequest(int? Revision, IReadOnlyList<ProposalItemInput?>? Items, string? PreviewToken);

public sealed record ApproveRequest(int? Revision, string? Comment);

public sealed record RejectRequest(int? Revision, string? Reason);

public sealed record RequestChangesRequest(int? Revision, string? Reason);

public sealed record RequireManualReviewRequest(int? Revision);

public sealed record CloseSubmissionRequest(int? Revision, string? Reason);

/// <summary>
/// Web endpoints for drafts, preview, submission, revision, withdrawal, limits, reuse of unsuccessful work, the
/// submission thread, the review queue and its decisions, queue preferences, and reviewer presence. Also registers the
/// review policy's settings, scheduled actions, and account and settings change handlers.
/// </summary>
public sealed class ContributionModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<DraftService>();
        services.AddScoped<ProposalEvaluator>();
        services.AddScoped<ContributionService>();
        services.AddScoped<SubmissionEvents>();
        services.AddScoped<ReviewService>();
        services.AddScoped<RecordLockService>();
        services.AddScoped<SubmissionCloser>();
        services.AddScoped<UnpublishedImageUsage>();
        services.AddScoped<SubmissionTimers>();
        services.AddScoped<ReviewPolicyService>();
        services.AddScoped<ReviewQueueService>();
        services.AddScoped<RevisionComparisonService>();
        services.AddScoped<OpenSubmissionRecheck>();
        services.AddScoped<SubmissionCommentService>();
        services.AddScoped<MemberReferences>();
        services.AddScoped<IMemberLifecycleHandler, ReviewLifecycleHandler>();
        services.AddScoped<IShareSettingsChangeHandler, ReviewSettingsChangeHandler>();
        services.AddScoped<IScheduledActionHandler, AutomaticApprovalHandler>();
        services.AddScoped<IScheduledActionHandler, DeferredRecheckHandler>();
        services.AddScoped<IScheduledActionHandler, CorrectionReminderHandler>();
        services.AddScoped<IScheduledActionHandler, CorrectionClosureHandler>();
        services.AddScoped<IScheduledActionHandler, DraftRetentionReminderHandler>();
        services.AddScoped<IScheduledActionHandler, DraftRetentionDeletionHandler>();
        services.AddScoped<IScheduledActionHandler, SubmissionRetentionReminderHandler>();
        services.AddScoped<IScheduledActionHandler, SubmissionRetentionDeletionHandler>();
        // The limit on open submissions per member. Records per submission, drafts, and the image budget are fixed.
        services.AddSingleton(new SettingsGroup("contributions", "Contributions", 52, [ShareSettings.MaxOpenSubmissions]));
        services.AddSingleton(new SettingsGroup("review", "Review policy", 55,
        [
            ShareSettings.AutomaticApprovalEnabled,
            ShareSettings.AutomaticApprovalHours,
            ShareSettings.AutomaticApprovalWithDuplicates,
            ShareSettings.CorrectionReminderHours,
            ShareSettings.CorrectionCloseHours,
        ]));
        foreach (var rule in ReviewSettingsRules.All)
        {
            services.AddSingleton<IShareSettingsRule>(rule);
        }
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var contributions = routes.Web.MapGroup("/contributions");
        contributions.MapGet("/limits", (RequestActor current, ContributionService service, CancellationToken ct) => service.GetLimitsAsync(current.Require(), ct));

        var drafts = routes.Web.MapGroup("/contributions/drafts");
        drafts.MapGet("", (int? page, string? recordId, RequestActor current, DraftService service, CancellationToken ct) => service.ListAsync(current.Require(), ct, page ?? 1, recordId));
        drafts.MapPost("", async (CreateDraftRequest request, RequestActor current, DraftService service, CancellationToken ct) =>
            Results.Json(await service.CreateAsync(current.Require(), request.Items, request.ReplaceDraftId, ct), statusCode: StatusCodes.Status201Created));
        drafts.MapGet("/{id:guid}", (Guid id, RequestActor current, DraftService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
        drafts.MapPut("/{id:guid}", (Guid id, UpdateDraftRequest request, RequestActor current, DraftService service, CancellationToken ct) =>
            service.UpdateAsync(current.Require(), id, request.Version, request.Items, ct));
        drafts.MapDelete("/{id:guid}", async (Guid id, RequestActor current, DraftService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(current.Require(), id, ct);
            return Results.NoContent();
        });
        drafts.MapPost("/{id:guid}/merge", (Guid id, MergeDraftRequest request, RequestActor current, DraftService service, CancellationToken ct) =>
            service.MergeAsync(current.Require(), id, request.BaseItems, request.Items, request.Resolutions, ct));
        drafts.MapPost("/{id:guid}/resolve", (Guid id, ResolveDraftRequest request, RequestActor current, DraftService service, CancellationToken ct) =>
            service.ResolveAsync(current.Require(), id, request.Version, request.Resolutions, ct));
        drafts.MapPost("/{id:guid}/preview", (Guid id, DraftVersionRequest request, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.PreviewDraftAsync(current.Require(), id, request.Version, ct));
        drafts.MapPost("/{id:guid}/submit", async (Guid id, SubmitDraftRequest request, RequestActor current, ContributionService service, CancellationToken ct) =>
            Results.Json(
                // The web app always previews and confirms before submitting.
                await service.SubmitDraftAsync(current.Require(), id, request.Version, request.PreviewToken, requirePreview: true, ct),
                statusCode: StatusCodes.Status201Created));

        var submissions = routes.Web.MapGroup("/contributions/submissions");
        submissions.MapGet("", (string? status, int? page, string? section, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.ListOwnAsync(current.Require(), status, ct, webPage: page ?? 1, section: section));
        submissions.MapGet("/{id:guid}", (Guid id, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.GetOwnAsync(current.Require(), id, ct));
        submissions.MapPost("/{id:guid}/preview", (Guid id, PreviewRevisionRequest request, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.PreviewRevisionAsync(current.Require(), id, request.Revision, request.Items, ct));
        submissions.MapPost("/{id:guid}/revise", (Guid id, ReviseRequest request, RequestActor current, ContributionService service, CancellationToken ct) =>
            // The web app previews and confirms a revision like a new submission.
            service.ReviseAsync(current.Require(), id, request.Revision, request.Items, request.PreviewToken, requirePreview: true, ct));
        submissions.MapPost("/{id:guid}/withdraw", (Guid id, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.WithdrawAsync(current.Require(), id, ct));
        submissions.MapPost("/{id:guid}/copy", async (Guid id, RequestActor current, ContributionService service, CancellationToken ct) =>
            Results.Json(await service.CopyToDraftAsync(current.Require(), id, ct), statusCode: StatusCodes.Status201Created));
        submissions.MapGet("/{id:guid}/comments", (Guid id, RequestActor current, SubmissionCommentService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), id, asReviewer: false, ct));
        submissions.MapPost("/{id:guid}/comments", async (Guid id, AddCommentRequest request, RequestActor current, SubmissionCommentService service, CancellationToken ct) =>
            Results.Json(await service.AddAsync(current.Require(), id, asReviewer: false, request, ct), statusCode: StatusCodes.Status201Created));

        var queue = routes.Web.MapGroup("/review");
        queue.MapGet("/preferences", (RequestActor current, ReviewQueueService service, CancellationToken ct) =>
            service.GetPreferencesAsync(current.Require(), ct));
        queue.MapPut("/preferences", (QueuePreferences request, RequestActor current, ReviewQueueService service, CancellationToken ct) =>
            service.SavePreferencesAsync(current.Require(), request, ct));

        var review = routes.Web.MapGroup("/review/submissions");
        review.MapGet("", (
            string? sort, string? contributor, string? recordType, DateTimeOffset? submittedFrom, DateTimeOffset? submittedTo,
            bool? potentialDuplicates, bool? resubmission, bool? manualReview, string? phase, bool? returnedToMe, int? page, int? pageSize, string? cursor,
            RequestActor current, ReviewQueueService service, CancellationToken ct) =>
            service.ListQueueAsync(current.Require(),
                new QueuePreferences(sort, contributor, recordType, submittedFrom, submittedTo, potentialDuplicates, resubmission, manualReview, phase, returnedToMe), ct,
                page, pageSize, cursor));
        review.MapGet("/{id:guid}", (Guid id, RequestActor current, ReviewQueueService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
        review.MapGet("/{id:guid}/next", (
            Guid id, string? sort, string? contributor, string? recordType, DateTimeOffset? submittedFrom, DateTimeOffset? submittedTo,
            bool? potentialDuplicates, bool? resubmission, bool? manualReview, string? phase, bool? returnedToMe,
            RequestActor current, ReviewQueueService service, CancellationToken ct) =>
            service.NextAsync(current.Require(), id,
                new QueuePreferences(sort, contributor, recordType, submittedFrom, submittedTo, potentialDuplicates, resubmission, manualReview, phase, returnedToMe), ct));
        review.MapPost("/{id:guid}/request-changes", (Guid id, RequestChangesRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.RequestChangesAsync(current.Require(), id, request.Revision, request.Reason, ct));
        review.MapPost("/{id:guid}/require-manual-review", (Guid id, RequireManualReviewRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.RequireManualReviewAsync(current.Require(), id, request.Revision, ct));
        review.MapPost("/{id:guid}/close", (Guid id, CloseSubmissionRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.CloseAsync(current.Require(), id, request.Revision, request.Reason, ct));
        review.MapGet("/{id:guid}/revisions/compare", (Guid id, int? from, int? to, RequestActor current, RevisionComparisonService service, CancellationToken ct) =>
            service.CompareAsync(current.Require(), id, from, to, asReviewer: true, ct));
        review.MapGet("/{id:guid}/comments", (Guid id, RequestActor current, SubmissionCommentService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), id, asReviewer: true, ct));
        review.MapPost("/{id:guid}/comments", async (Guid id, AddCommentRequest request, RequestActor current, SubmissionCommentService service, CancellationToken ct) =>
            Results.Json(await service.AddAsync(current.Require(), id, asReviewer: true, request, ct), statusCode: StatusCodes.Status201Created));
        review.MapPost("/{id:guid}/presence", (Guid id, PresenceRequest request, RequestActor current, ReviewQueueService service, CancellationToken ct) =>
            service.HeartbeatAsync(current.Require(), id, request.Revision, ct));
        review.MapDelete("/{id:guid}/presence", async (Guid id, RequestActor current, ReviewQueueService service, CancellationToken ct) =>
        {
            await service.LeaveAsync(current.Require(), id, ct);
            return Results.NoContent();
        });
        review.MapPost("/{id:guid}/approve", (Guid id, ApproveRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.ApproveAsync(current.Require(), id, request.Revision, request.Comment, ct));
        review.MapPost("/{id:guid}/reject", (Guid id, RejectRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.RejectAsync(current.Require(), id, request.Revision, request.Reason, ct));
    }
}
