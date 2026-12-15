using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Backup;

/// <summary>
/// Backup and restore (decision record 0018): the restorer and its post-restore steps for the CLI, and the review state
/// after a restore for the web app. <c>GET /api/web/admin/restore-review</c> reports the state and
/// <c>POST /api/web/admin/restore-review/reopen</c> lets an Administrator reopen the share for all members.
/// </summary>
public sealed class BackupModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<RestoreReviewState>();
        services.AddSingleton<IMemberAccessCheck, RestoreReviewCheck>();
        services.AddScoped<RestoreReviewService>();
        services.AddScoped<BackupRestorer>();
        services.AddSingleton<IPostRestoreStep, EndRestoredSessionsStep>();
        services.AddSingleton<IPostRestoreStep, RevokeRestoredApiKeysStep>();
        services.AddSingleton<IPostRestoreStep, EnterRestoreReviewStep>();
        services.AddSingleton<IPostRestoreStep, AuditRestoreStep>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var review = routes.Web.MapGroup("/admin/restore-review");
        review.MapGet("", (RequestActor current, RestoreReviewService service, CancellationToken ct) => service.GetAsync(current.Require(), ct));
        review.MapPost("/reopen", (RequestActor current, RestoreReviewService service, CancellationToken ct) => service.ReopenAsync(current.Require(), ct));
    }
}
