using Metashare.Server.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Server.Features.Email;

public sealed class EmailModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<IEmailTransport, SmtpEmailTransport>();
        services.AddScoped<EmailDelivery>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
    }
}
