using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.ApiKeys;

public sealed record CreateApiKeyRequest(string? Name, IReadOnlyList<string>? Permissions, DateTimeOffset? ExpiresAt);

public sealed class ApiKeyModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ApiKeyService>();
        services.AddScoped<ApiKeyAuthenticator>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var keys = routes.Web.MapGroup("/account/api-keys");
        keys.MapGet("", (int? page, RequestActor current, ApiKeyService service, CancellationToken ct) => service.ListAsync(current.Require(), ct, page ?? 1));
        keys.MapPost("", async (CreateApiKeyRequest request, RequestActor current, ApiKeyService service, CancellationToken ct) =>
            Results.Json(
                await service.CreateAsync(current.Require(), request.Name, request.Permissions, request.ExpiresAt, ct),
                statusCode: StatusCodes.Status201Created));
        keys.MapDelete("/{id}", async (string id, RequestActor current, ApiKeyService service, CancellationToken ct) =>
        {
            await service.RevokeAsync(current.Require(), id, ct);
            return Results.NoContent();
        });
    }
}
