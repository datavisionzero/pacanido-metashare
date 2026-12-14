using Metashare.Core.Errors;
using Metashare.Core.Setup;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Setup;

public sealed class SetupModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<SetupEnvironmentProvider>();
        services.AddScoped<SetupService>();
        services.AddScoped<IStartupTask, SetupCodeStartupTask>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapPost("/setup", CompleteSetupAsync).WithMetadata(new AllowWithoutForgeryTokenAttribute());
    }

    private static async Task<IResult> CompleteSetupAsync(
        SetupRequest request, HttpContext http, SetupService setup, AttemptThrottle throttle, CancellationToken cancellationToken)
    {
        var address = AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress);
        throttle.EnsureAllowed((AttemptThrottle.SetupPerAddress, address));
        try
        {
            await setup.CompleteAsync(request, cancellationToken);
        }
        catch (MetashareException ex) when (ex.Code == "invalid_setup_code")
        {
            throttle.Record((AttemptThrottle.SetupPerAddress, address));
            throw;
        }
        return Results.Json(new { }, statusCode: StatusCodes.Status201Created);
    }
}

/// <summary>Prepares the setup code after migrations and before the server accepts requests.</summary>
public sealed class SetupCodeStartupTask(SetupService setup, MetashareOptions options) : IStartupTask
{
    public Task RunAsync(CancellationToken cancellationToken) => setup.EnsureCodeAsync(options.SetupCode, cancellationToken);
}
