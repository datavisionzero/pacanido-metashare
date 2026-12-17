using Metashare.Server.Features.Access;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.History;

/// <summary>
/// Record history, its 30-day retention, and restoration of a retained revision (decision record 0020). The services
/// hold every rule; the web endpoints are thin.
/// </summary>
public sealed class HistoryModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<HistoryTimers>();
        services.AddScoped<HistoryService>();
        services.AddScoped<RestorationService>();
        services.AddScoped<IScheduledActionHandler, RevisionExpiryHandler>();
        services.AddScoped<IScheduledActionHandler, ApprovalDetailsExpiryHandler>();
        services.AddScoped<IScheduledActionHandler, MergeDetailsExpiryHandler>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var history = routes.Web.MapGroup("/records/{id}/history");
        history.MapGet("", (string id, int? page, RequestActor current, HistoryService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), id, ct, page ?? 1));
        history.MapGet("/compare", (string id, int? from, int? to, RequestActor current, HistoryService service, CancellationToken ct) =>
            service.CompareAsync(current.Require(), id, from, to, ct));
        history.MapGet("/{revision:int}", (string id, int revision, RequestActor current, HistoryService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, revision, ct));
        history.MapPost("/{revision:int}/restore/preview", (string id, int revision, RequestActor current, RestorationService service, CancellationToken ct) =>
            service.PreviewAsync(current.Require(), id, revision, ct));
        history.MapPost("/{revision:int}/restore", async (string id, int revision, RestoreRequest request, RequestActor current, RestorationService service, CancellationToken ct) =>
        {
            var result = await service.RestoreAsync(current.Require(), id, revision, request, ct);
            return Results.Json(result, statusCode: StatusCodes.Status201Created);
        });
    }
}
