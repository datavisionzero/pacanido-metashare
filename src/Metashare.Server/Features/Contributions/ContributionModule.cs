using Metashare.Core.Catalog;
using Metashare.Server.Features.Access;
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

/// <summary>Web endpoints for drafts, preview, submission, revision, withdrawal, limits, and the review queue.</summary>
public sealed class ContributionModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<DraftService>();
        services.AddScoped<ProposalEvaluator>();
        services.AddScoped<ContributionService>();
        services.AddScoped<ReviewService>();
        services.AddScoped<RecordLockService>();
        services.AddScoped<SubmissionCloser>();
        services.AddScoped<UnpublishedImageUsage>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var contributions = routes.Web.MapGroup("/contributions");
        contributions.MapGet("/limits", (RequestActor current, ContributionService service, CancellationToken ct) => service.GetLimitsAsync(current.Require(), ct));

        var drafts = routes.Web.MapGroup("/contributions/drafts");
        drafts.MapGet("", (RequestActor current, DraftService service, CancellationToken ct) => service.ListAsync(current.Require(), ct));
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
        submissions.MapGet("", (string? status, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.ListOwnAsync(current.Require(), status, ct));
        submissions.MapGet("/{id:guid}", (Guid id, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.GetOwnAsync(current.Require(), id, ct));
        submissions.MapPost("/{id:guid}/preview", (Guid id, PreviewRevisionRequest request, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.PreviewRevisionAsync(current.Require(), id, request.Revision, request.Items, ct));
        submissions.MapPost("/{id:guid}/revise", (Guid id, ReviseRequest request, RequestActor current, ContributionService service, CancellationToken ct) =>
            // The web app previews and confirms a revision like a new submission.
            service.ReviseAsync(current.Require(), id, request.Revision, request.Items, request.PreviewToken, requirePreview: true, ct));
        submissions.MapPost("/{id:guid}/withdraw", (Guid id, RequestActor current, ContributionService service, CancellationToken ct) =>
            service.WithdrawAsync(current.Require(), id, ct));

        var review = routes.Web.MapGroup("/review/submissions");
        review.MapGet("", (RequestActor current, ReviewService service, CancellationToken ct) => service.ListQueueAsync(current.Require(), ct));
        review.MapGet("/{id:guid}", (Guid id, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
        review.MapPost("/{id:guid}/approve", (Guid id, ApproveRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.ApproveAsync(current.Require(), id, request.Revision, request.Comment, ct));
        review.MapPost("/{id:guid}/reject", (Guid id, RejectRequest request, RequestActor current, ReviewService service, CancellationToken ct) =>
            service.RejectAsync(current.Require(), id, request.Revision, request.Reason, ct));
    }
}
