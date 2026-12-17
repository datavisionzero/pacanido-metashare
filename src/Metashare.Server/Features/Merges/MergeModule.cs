using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Merges;

/// <summary>Merging published duplicates and resolving retired record IDs (decision record 0020).</summary>
public sealed class MergeModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<RecordRedirects>();
        services.AddScoped<MergeService>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var merges = routes.Web.MapGroup("/review/merges");
        merges.MapPost("/preview", (MergeRequest request, RequestActor current, MergeService service, CancellationToken ct) =>
            service.PreviewAsync(current.Require(), request, ct));
        merges.MapPost("", async (MergeRequest request, RequestActor current, MergeService service, CancellationToken ct) =>
        {
            var result = await service.MergeAsync(current.Require(), request, ct);
            return Results.Json(result, statusCode: StatusCodes.Status201Created);
        });
        merges.MapGet("", (string? recordId, int? page, RequestActor current, MergeService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), recordId, ct, page ?? 1));
        merges.MapGet("/{id:guid}", (Guid id, RequestActor current, MergeService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), id, ct));
    }
}
