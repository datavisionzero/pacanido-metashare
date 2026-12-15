using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Archive;

/// <summary>
/// Archival, reactivation, archive retention, requests to archive or to move a reserved OSHash, and the direct actions
/// of Moderators and Administrators (decision record 0019). The services hold every rule, so the Contribution API can
/// reuse them.
/// </summary>
public sealed class ArchiveModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ArchiveService>();
        services.AddScoped<RequestClaims>();
        services.AddScoped<RequestEvaluator>();
        services.AddScoped<RequestPublisher>();
        services.AddScoped<ReservedHashTransfer>();
        services.AddScoped<DirectModeration>();
        services.AddScoped<ModerationService>();
        services.AddScoped<ArchivedCorrectionService>();
        services.AddScoped<ArchiveQueries>();
        services.AddScoped<ArchivalPreviewQueries>();
        services.AddScoped<ArchiveRequestService>();
        services.AddScoped<IScheduledActionHandler, ArchiveRetentionHandler>();
        // IArchivedRecordReferences is registered by the image feature (ImagesModule).
        services.AddSingleton(new SettingsGroup("archive", "Archive", 58, [ShareSettings.ArchiveRetentionDays]));
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var archive = routes.Web.MapGroup("/archive");
        archive.MapGet("", (string? type, string? cause, string? q, string? cursor, int? pageSize, RequestActor current, ArchiveQueries queries, CancellationToken ct) =>
            queries.ListAsync(current.Require(), type, cause, q, cursor, pageSize, ct));
        archive.MapGet("/{recordId}", (string recordId, RequestActor current, ArchiveQueries queries, CancellationToken ct) =>
            queries.GetAsync(current.Require(), recordId, ct));

        routes.Web.MapGet("/archived-records/{recordId}", (string recordId, RequestActor current, ArchiveQueries queries, CancellationToken ct) =>
            queries.GetForContributorAsync(current.Require(), recordId, ct));
        routes.Web.MapGet("/records/{recordId}/archival-preview", (string recordId, RequestActor current, ArchivalPreviewQueries queries, CancellationToken ct) =>
            queries.GetAsync(current.Require(), recordId, ct));
        routes.Web.MapGet("/records/{recordId}/archival-request", (string recordId, RequestActor current, ArchiveRequestService service, CancellationToken ct) =>
            service.GetArchivalRequestAsync(current.Require(), recordId, ct));
        routes.Web.MapPost("/records/{recordId}/archival-requests", async (string recordId, ArchivalRequestInput request, RequestActor current, ArchiveRequestService service, CancellationToken ct) =>
            Results.Json(await service.RequestArchivalAsync(current.Require(), recordId, request, ct), statusCode: StatusCodes.Status201Created));
        routes.Web.MapPost("/reassignment-requests", async (ReassignmentRequestInput request, RequestActor current, ArchiveRequestService service, CancellationToken ct) =>
            Results.Json(await service.RequestReassignmentAsync(current.Require(), request, ct), statusCode: StatusCodes.Status201Created));

        var moderation = routes.Web.MapGroup("/moderation");
        moderation.MapPost("/records/{recordId}/archive", (string recordId, ModerationReasonRequest request, RequestActor current, ModerationService service, CancellationToken ct) =>
            service.ArchiveAsync(current.Require(), recordId, request, ct));
        moderation.MapPost("/records/{recordId}/reactivate", (string recordId, ReactivateRecordRequest request, RequestActor current, ModerationService service, CancellationToken ct) =>
            service.ReactivateAsync(current.Require(), recordId, request, ct));
        moderation.MapGet("/records/{recordId}/archived-correction", (string recordId, RequestActor current, ArchivedCorrectionService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), recordId, ct));
        moderation.MapPost("/records/{recordId}/archived-correction",
            (string recordId, ArchivedCorrectionRequest request, RequestActor current, ArchivedCorrectionService service, CancellationToken ct) =>
                service.CorrectAsync(current.Require(), recordId, request, ct));
        moderation.MapPost("/videos/{videoId}/versions/{versionId}/remove",
            (string videoId, string versionId, RemoveVersionRequest request, RequestActor current, ModerationService service, CancellationToken ct) =>
                service.RemoveVersionAsync(current.Require(), videoId, versionId, request, ct));
        moderation.MapPost("/associations/{associationId:long}/transfer",
            (long associationId, TransferReservedHashRequest request, RequestActor current, ModerationService service, CancellationToken ct) =>
                service.TransferReservedHashAsync(current.Require(), associationId, request, ct));
    }
}
