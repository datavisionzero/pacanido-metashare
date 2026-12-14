using Metashare.Core.Settings;
using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Settings;

public sealed class SettingsModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ShareSettingsStore>();
        services.AddScoped<AdminSettingsService>();
        foreach (var group in MembershipSettingsGroups.All)
        {
            services.AddSingleton(group);
        }
        foreach (var rule in ShareSettingsRules.Membership)
        {
            services.AddSingleton<IShareSettingsRule>(rule);
        }
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var admin = routes.Web.MapGroup("/admin/settings");
        admin.MapGet("", (RequestActor current, AdminSettingsService service, CancellationToken ct) => service.GetAsync(current.Require(), ct));
        admin.MapPatch("", (UpdateSettingsRequest request, RequestActor current, AdminSettingsService service, CancellationToken ct) =>
            service.UpdateAsync(current.Require(), request, ct));
        admin.MapPost("/email/test", (TestEmailRequest request, RequestActor current, AdminSettingsService service, CancellationToken ct) =>
            service.SendTestAsync(current.Require(), request.Recipient, ct));
    }
}
