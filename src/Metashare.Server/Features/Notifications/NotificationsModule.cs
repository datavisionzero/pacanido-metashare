using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Notifications;

/// <summary>In-app notifications: the notifier every feature writes through, and the member's notification center.</summary>
public sealed class NotificationsModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<INotifier, DatabaseNotifier>();
        services.AddScoped<NotificationService>();
        services.AddScoped<NotificationTitles>();
        services.AddScoped<IMemberLifecycleHandler, NotificationLifecycleHandler>();
        services.AddScoped<NotificationPreferenceService>();
        services.AddScoped<NotificationRelevance>();
        services.AddSingleton<NotificationEmailDispatcher>();
        services.AddHostedService<NotificationEmailWorker>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var notifications = routes.Web.MapGroup("/notifications");
        notifications.MapGet("", (string? cursor, int? limit, bool? unread, RequestActor current, NotificationService service, CancellationToken ct) =>
            service.ListAsync(current.Require(), cursor, limit, unread == true, ct));
        notifications.MapGet("/unread-count", (RequestActor current, NotificationService service, CancellationToken ct) =>
            service.CountUnreadAsync(current.Require(), ct));
        // Marking a notice as read changes nothing in the share, so a write restriction does not block it.
        notifications.MapPost("/{id:guid}/read", (Guid id, RequestActor current, NotificationService service, CancellationToken ct) =>
            service.MarkReadAsync(current.Require(), id, ct)).WithMetadata(new ExemptFromWriteChecksAttribute());
        notifications.MapPost("/read-all", (RequestActor current, NotificationService service, CancellationToken ct) =>
            service.MarkAllReadAsync(current.Require(), ct)).WithMetadata(new ExemptFromWriteChecksAttribute());

        // Delivery settings are personal and change nothing in the share, so a write restriction does not block them.
        var settings = routes.Web.MapGroup("/account/notification-settings");
        settings.MapGet("", (RequestActor current, NotificationPreferenceService service, CancellationToken ct) =>
            service.GetAsync(current.Require(), ct));
        settings.MapPut("", (UpdateNotificationSettingsRequest request, RequestActor current, NotificationPreferenceService service, CancellationToken ct) =>
            service.UpdateAsync(current.Require(), request, ct)).WithMetadata(new ExemptFromWriteChecksAttribute());
    }
}
