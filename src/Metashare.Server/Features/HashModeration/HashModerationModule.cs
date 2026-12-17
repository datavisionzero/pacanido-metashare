using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.HashModeration;

/// <summary>
/// Web endpoints for confirming and reporting OSHash matches, the review of reported matches and hash blocks, and the
/// cleanup after misuse (decision record 0016). The services hold every rule, so the Contribution API can reuse them.
/// </summary>
public sealed class HashModerationModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<HashGuard>();
        services.AddScoped<ConflictClaims>();
        services.AddScoped<HashDecisionHistory>();
        services.AddScoped<AssociationLifecycle>();
        services.AddScoped<MatchService>();
        services.AddScoped<MatchObservations>();
        services.AddScoped<HashReviewService>();
        services.AddScoped<MisuseCleanupService>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var versions = routes.Web.MapGroup("/records/{videoId}/versions/{versionId}");
        versions.MapPost("/confirm", (string videoId, string versionId, ConfirmMatchRequest request, RequestActor current, MatchService service, CancellationToken ct) =>
            service.ConfirmAsync(current.Require(), videoId, versionId, request, ct));
        versions.MapPost("/reports", async (string videoId, string versionId, ReportMatchRequest request, RequestActor current, MatchService service, CancellationToken ct) =>
        {
            var result = await service.ReportAsync(current.Require(), videoId, versionId, request, ct);
            return Results.Json(result, statusCode: result.Outcome == "created" ? StatusCodes.Status201Created : StatusCodes.Status200OK);
        });

        var own = routes.Web.MapGroup("/match-reports");
        own.MapGet("", (int? page, string? q, RequestActor current, MatchService service, CancellationToken ct) => service.ListOwnReportsAsync(current.Require(), ct, page ?? 1, q: q));
        own.MapGet("/{id:guid}", (Guid id, RequestActor current, MatchService service, CancellationToken ct) => service.GetOwnReportAsync(current.Require(), id, ct));

        var reports = routes.Web.MapGroup("/review/match-reports");
        reports.MapGet("", (int? page, int? pageSize, string? q, string? cursor, RequestActor current, HashReviewService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), ct, page, pageSize, q, cursor));
        reports.MapGet("/{associationId:long}", (long associationId, RequestActor current, HashReviewService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), associationId, ct));
        reports.MapGet("/{associationId:long}/history", (long associationId, RequestActor current, HashDecisionHistory service, CancellationToken ct) =>
            service.ForMatchAsync(current.Require(), associationId, ct));
        reports.MapPost("/{associationId:long}/decide", (long associationId, DecideReportsRequest request, RequestActor current, HashReviewService service, CancellationToken ct) =>
            service.DecideAsync(current.Require(), associationId, request, ct));

        routes.Web.MapGet("/review/hash-history", (int? page, int? pageSize, string? kind, RequestActor current, HashDecisionHistory service, CancellationToken ct) =>
            service.ListAsync(current.Require(), ct, page, pageSize, kind));
        // A text filter may hold an OSHash, so it travels in the body and never reaches a URL or a request log.
        routes.Web.MapPost("/review/hash-history/search", (HashHistoryQuery? query, RequestActor current, HashDecisionHistory service, CancellationToken ct) =>
            service.SearchAsync(current.Require(), query, ct));

        var blocks = routes.Web.MapGroup("/review/hash-blocks");
        blocks.MapGet("", (bool? includeLifted, int? page, RequestActor current, HashReviewService service, CancellationToken ct) =>
            service.ListBlocksAsync(current.Require(), includeLifted ?? false, ct, page ?? 1));
        blocks.MapPost("/{id:long}/lift", (long id, LiftBlockRequest request, RequestActor current, HashReviewService service, CancellationToken ct) =>
            service.LiftAsync(current.Require(), id, request, ct));

        var cleanup = routes.Web.MapGroup("/review/members/{username}/hash-contributions");
        cleanup.MapGet("", (string username, DateTimeOffset? since, int? page, RequestActor current, MisuseCleanupService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), username, since, ct, page ?? 1));
        cleanup.MapPost("/preview", (string username, CleanupSelection request, RequestActor current, MisuseCleanupService service, CancellationToken ct) =>
            service.PreviewAsync(current.Require(), username, request, ct));
        cleanup.MapPost("/remove", (string username, CleanupRemoveRequest request, RequestActor current, MisuseCleanupService service, CancellationToken ct) =>
            service.RemoveAsync(current.Require(), username, request, ct));
    }
}
