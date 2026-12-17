using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.ContentReports;

/// <summary>
/// Community content reports and restrictions (decision record 0021). The services hold every rule, so the
/// Contribution API can reuse them; the endpoints are thin. Catalog reports are decided in the review area, member
/// profile reports in administration.
/// </summary>
public sealed class ContentReportsModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ContentRestrictions>();
        services.AddScoped<PublishedContent>();
        services.AddScoped<ContributionRedaction>();
        services.AddScoped<ContentReportService>();
        services.AddScoped<ContentReviewService>();
        services.AddScoped<History.IRevisionRestorationCheck, ContentRestorationCheck>();
        services.AddScoped<Merges.IRecordMergeHandler, ContentMergeHandler>();
        services.AddScoped<IMemberLifecycleHandler, ContentReportLifecycleHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var own = routes.Web.MapGroup("/content-reports");
        own.MapPost("", async (ContentReportRequest request, RequestActor current, ContentReportService service, CancellationToken ct) =>
        {
            var result = await service.ReportAsync(current.Require(), request, ct);
            return Results.Json(result, statusCode: result.Outcome == "created" ? StatusCodes.Status201Created : StatusCodes.Status200OK);
        });
        own.MapGet("", (int? page, string? subject, string? profile, string? q, RequestActor current, ContentReportService service, CancellationToken ct) => service.ListOwnAsync(current.Require(), ct, page ?? 1, subject: subject, profile: profile, q: q));
        own.MapGet("/{id:guid}", (Guid id, RequestActor current, ContentReportService service, CancellationToken ct) => service.GetOwnAsync(current.Require(), id, ct));

        // Catalog reports: Moderators and Administrators in the review area.
        var review = routes.Web.MapGroup("/review/content-reports");
        review.MapGet("", (int? page, int? pageSize, string? q, string? cursor, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), profiles: false, ct, page, pageSize, q, cursor));
        review.MapGet("/{subjectKey}", (string subjectKey, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), subjectKey, profiles: false, ct));
        review.MapPost("/{subjectKey}/decide", (string subjectKey, ContentDecisionRequest request, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.DecideAsync(current.Require(), subjectKey, profiles: false, request, ct));

        var decisions = routes.Web.MapGroup("/review/content-decisions");
        decisions.MapGet("", (string? recordId, bool? activeOnly, int? page, string? q, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.ListDecisionsAsync(current.Require(), profiles: false, recordId, null, activeOnly ?? false, ct, page ?? 1, q));
        decisions.MapPost("/{id:guid}/reverse", (Guid id, ContentReversalRequest request, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.ReverseAsync(current.Require(), id, profiles: false, request, ct));
        routes.Web.MapGet("/review/content/records/{recordId}", (string recordId, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.InspectRecordAsync(current.Require(), recordId, ct));

        // Member profile reports: Administrators only, in administration.
        var profiles = routes.Web.MapGroup("/admin/profile-reports");
        profiles.MapGet("", (int? page, int? pageSize, string? q, string? cursor, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), profiles: true, ct, page, pageSize, q, cursor));
        profiles.MapGet("/{subjectKey}", (string subjectKey, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), subjectKey, profiles: true, ct));
        profiles.MapPost("/{subjectKey}/decide", (string subjectKey, ContentDecisionRequest request, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.DecideAsync(current.Require(), subjectKey, profiles: true, request, ct));
        var profileDecisions = routes.Web.MapGroup("/admin/profile-decisions");
        profileDecisions.MapGet("", (string? username, bool? activeOnly, int? page, string? q, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.ListDecisionsAsync(current.Require(), profiles: true, null, username, activeOnly ?? false, ct, page ?? 1, q));
        profileDecisions.MapPost("/{id:guid}/reverse", (Guid id, ContentReversalRequest request, RequestActor current, ContentReviewService service, CancellationToken ct) =>
            service.ReverseAsync(current.Require(), id, profiles: true, request, ct));
    }
}
