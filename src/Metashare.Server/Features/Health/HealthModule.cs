using System.Reflection;
using Metashare.Server.Data;
using Metashare.Server.Features.Setup;
using Metashare.Server.Hosting;
using Npgsql;

namespace Metashare.Server.Features.Health;

public static class MetashareVersion
{
    /// <summary>The installed version without build metadata, for example <c>0.1.0-rc.1</c>.</summary>
    public static string Current { get; } = Read();

    private static string Read()
    {
        var informational = typeof(MetashareVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "0.0.0";
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? informational[..plus] : informational;
    }
}

/// <summary>The readiness document. <c>setup</c> is present once the service is ready.</summary>
public sealed record ReadinessView(string Status, string? Setup, string Version);

public sealed class HealthModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Root.MapGet("/healthz", () => Results.Json(new { status = "alive" }));
        routes.Root.MapGet("/readyz", GetReadinessAsync);
    }

    /// <summary>Succeeds only after migrations and startup tasks, and reports whether setup is pending or complete.</summary>
    private static async Task<IResult> GetReadinessAsync(StartupState startup, SetupService setup, HttpContext http, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!startup.DatabaseReady)
        {
            return Results.Json(new ReadinessView("starting", null, MetashareVersion.Current), statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        try
        {
            var status = await setup.GetStatusAsync(cancellationToken);
            return Results.Json(new ReadinessView("ready", status == SetupStatus.Complete ? "complete" : "pending", MetashareVersion.Current));
        }
        catch (NpgsqlException)
        {
            return Results.Json(new ReadinessView("unavailable", null, MetashareVersion.Current), statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
