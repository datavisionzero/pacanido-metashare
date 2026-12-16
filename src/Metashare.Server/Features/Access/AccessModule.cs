using Metashare.Server.Features.Members;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Access;

public sealed class AccessModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<RequestActor>();
        services.AddScoped<MemberAccessGate>();
        services.AddScoped<MemberWriteGate>();
        services.AddTransient<IStartupFilter, WebRequestSizeLimitStartupFilter>();
        services.AddSingleton<IMemberAccessCheck, ActiveAccountCheck>();
        services.AddSingleton<IMemberAccessCheck, SuspensionCheck>();
        services.AddSingleton<AttemptThrottle>();
        services.AddSingleton(MemberActionLimits.Default);
        services.AddSingleton<MemberActionThrottle>();
        services.AddSingleton<MemberPasswords>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
    }
}
