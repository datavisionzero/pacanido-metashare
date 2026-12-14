using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Settings;

public sealed class SettingsModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<ShareSettingsStore>();

    public void MapEndpoints(MetashareRoutes routes)
    {
        // The administration settings endpoints arrive with the administration area.
    }
}
