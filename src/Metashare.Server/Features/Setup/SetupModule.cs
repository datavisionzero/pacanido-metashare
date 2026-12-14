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
        routes.Web.MapPost("/setup", CompleteSetupAsync)
            .WithMetadata(new AllowWithoutForgeryTokenAttribute(), new AllowWhileRestrictedAttribute(), new ExemptFromWriteChecksAttribute());
    }

    private static async Task<IResult> CompleteSetupAsync(
        SetupRequest request, HttpContext http, SetupService setup, AttemptThrottle throttle, CancellationToken cancellationToken)
    {
        // The attempt counts before the code is checked, so parallel guesses cannot pass the limit together. Only a
        // rejected code keeps counting.
        var address = AttemptThrottle.AddressKey(http.Connection.RemoteIpAddress);
        throttle.Acquire((AttemptThrottle.SetupPerAddress, address));
        SetupCompleted completed;
        try
        {
            completed = await setup.CompleteAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not MetashareException { Code: "invalid_setup_code" })
        {
            throttle.Refund((AttemptThrottle.SetupPerAddress, address));
            throw;
        }
        throttle.Refund((AttemptThrottle.SetupPerAddress, address));
        return Results.Json(new { warnings = completed.Warnings }, statusCode: StatusCodes.Status201Created);
    }
}

/// <summary>Prepares the setup code after migrations and before the server accepts requests.</summary>
public sealed class SetupCodeStartupTask(SetupService setup, MetashareOptions options) : IStartupTask
{
    public Task RunAsync(CancellationToken cancellationToken) => setup.EnsureCodeAsync(options.SetupCode, cancellationToken);
}
