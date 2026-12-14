using Metashare.Server.Features.Access;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Server.Features.Documents;

/// <summary>Community documents, acknowledgments, and the access rules they impose.</summary>
public sealed class DocumentsModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<DocumentService>();
        services.AddScoped<AcknowledgmentState>();
        services.AddScoped<IMemberAccessCheck, FullAcknowledgmentRestrictionCheck>();
        services.AddScoped<IMemberWriteCheck, AcknowledgmentWriteCheck>();
        // The notification feature replaces this fallback with real in-app notifications.
        services.TryAddScoped<INotifier, DiscardingNotifier>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var documents = routes.Web.MapGroup("/documents").WithMetadata(new AllowWhileRestrictedAttribute());
        documents.MapGet("", (RequestActor current, DocumentService service, CancellationToken ct) =>
            service.ListAsync(current.Actor, current.Member, ct));
        documents.MapGet("/{kind}", (string kind, RequestActor current, DocumentService service, CancellationToken ct) =>
            service.GetAsync(current.Actor, kind, ct));
        documents.MapPost("/{kind}/acknowledgment", (string kind, AcknowledgeRequest request, RequestActor current, DocumentService service, CancellationToken ct) =>
            service.AcknowledgeAsync(current.Require(), current.Member!, kind, request.Revision, ct))
            .WithMetadata(new ExemptFromWriteChecksAttribute());

        var admin = routes.Web.MapGroup("/admin/documents");
        admin.MapGet("", (RequestActor current, DocumentService service, CancellationToken ct) => service.AdminListAsync(current.Require(), ct));
        admin.MapGet("/{kind}", (string kind, RequestActor current, DocumentService service, CancellationToken ct) =>
            service.AdminGetAsync(current.Require(), kind, ct));
        admin.MapGet("/{kind}/revisions/{revision:int}", (string kind, int revision, RequestActor current, DocumentService service, CancellationToken ct) =>
            service.AdminGetRevisionAsync(current.Require(), kind, revision, ct));
        admin.MapPut("/{kind}/draft", (string kind, SaveDraftRequest request, RequestActor current, DocumentService service, CancellationToken ct) =>
            service.SaveDraftAsync(current.Require(), kind, request, ct));
        admin.MapDelete("/{kind}/draft", async (string kind, RequestActor current, DocumentService service, CancellationToken ct) =>
        {
            await service.DiscardDraftAsync(current.Require(), kind, ct);
            return Results.NoContent();
        });
        admin.MapPost("/{kind}/publish", async (string kind, PublishRequest request, RequestActor current, DocumentService service, CancellationToken ct) =>
            Results.Json(await service.PublishAsync(current.Require(), kind, request, ct), statusCode: StatusCodes.Status201Created));
        admin.MapPut("/{kind}/settings", (string kind, DocumentSettingsRequest request, RequestActor current, DocumentService service, CancellationToken ct) =>
            service.UpdateSettingsAsync(current.Require(), kind, request, ct));
    }
}

/// <summary>Discards notifications until the notification feature provides its own <see cref="INotifier"/>.</summary>
public sealed class DiscardingNotifier : INotifier
{
    public void Notify(Guid memberId, string kind, string? subjectType = null, string? subjectId = null, object? data = null)
    {
    }
}
