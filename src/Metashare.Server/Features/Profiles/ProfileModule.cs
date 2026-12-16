using System.Text.Json.Nodes;
using Metashare.Core.Members;
using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Profiles;

/// <summary>
/// The active profile for members (with the generated pacanido file), the Administrators' profile editor with its
/// private working copy, preview, and publication, and the share requirements. There is deliberately no endpoint that
/// accepts a profile file: profiles are made in the editor only.
/// </summary>
public sealed class ProfileModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ProfileStore>();
        services.AddScoped<ExternalIdClaimService>();
        services.AddScoped<ProfileDependencies>();
        services.AddScoped<ProfileEditorService>();
        services.AddScoped<CatalogRequirementsService>();
        services.AddScoped<Images.IArtworkRequirementSource, CatalogArtworkRequirements>();
        services.AddScoped<History.IRevisionRestorationCheck, RevisionProfileContext>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var profile = routes.Web.MapGroup("/profile");
        profile.MapGet("", (RequestActor current, ProfileEditorService service, CancellationToken ct) => service.GetActiveAsync(current.Require(), ct));
        profile.MapGet("/export", async (RequestActor current, ProfileEditorService service, CancellationToken ct) =>
        {
            var (fileName, content) = await service.ExportAsync(current.Require(), ct);
            return Results.File(content, "application/json", fileName);
        });

        var admin = routes.Web.MapGroup("/admin/profile");
        admin.MapGet("/slots", (RequestActor current) =>
        {
            var actor = current.Require();
            actor.RequireWeb();
            actor.Require(Permission.ManageShareSettings);
            return ProfileEditorService.Slots();
        });
        admin.MapGet("/draft", async (RequestActor current, ProfileEditorService service, CancellationToken ct) =>
            await service.GetDraftAsync(current.Require(), ct) is { } draft ? Results.Json(draft) : Results.NoContent());
        admin.MapPost("/draft", async (StartProfileDraftRequest request, RequestActor current, ProfileEditorService service, CancellationToken ct) =>
            Results.Json(await service.StartAsync(current.Require(), request, ct), statusCode: StatusCodes.Status201Created));
        admin.MapPut("/draft", (JsonObject? body, RequestActor current, ProfileEditorService service, CancellationToken ct) =>
            service.SaveAsync(current.Require(), body, ct));
        admin.MapDelete("/draft", async (int? version, RequestActor current, ProfileEditorService service, CancellationToken ct) =>
        {
            await service.DiscardAsync(current.Require(), version, ct);
            return Results.NoContent();
        });
        admin.MapPost("/draft/preview", (ProfilePreviewRequest request, RequestActor current, ProfileEditorService service, CancellationToken ct) =>
            service.PreviewAsync(current.Require(), request, ct));
        admin.MapPost("/draft/publish", (ProfilePublishRequest request, RequestActor current, ProfileEditorService service, CancellationToken ct) =>
            service.PublishAsync(current.Require(), request, ct));

        var requirements = routes.Web.MapGroup("/admin/catalog/requirements");
        requirements.MapGet("", (RequestActor current, CatalogRequirementsService service, CancellationToken ct) => service.GetAsync(current.Require(), ct));
        requirements.MapPost("/preview", (CatalogRequirementsRequest request, RequestActor current, CatalogRequirementsService service, CancellationToken ct) =>
            service.PreviewAsync(current.Require(), request, ct));
        requirements.MapPut("", (CatalogRequirementsRequest request, RequestActor current, CatalogRequirementsService service, CancellationToken ct) =>
            service.UpdateAsync(current.Require(), request, ct));
    }
}
