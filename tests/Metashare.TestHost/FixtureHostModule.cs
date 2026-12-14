using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.TestHost;

/// <summary>System time plus an adjustable offset, so browser tests can move time forward while it keeps running.</summary>
public sealed class ControllableClock : TimeProvider
{
    private readonly Lock _gate = new();
    private TimeSpan _offset;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return base.GetUtcNow() + _offset;
        }
    }

    public void Advance(TimeSpan by)
    {
        lock (_gate)
        {
            _offset += by;
        }
    }

    public void Set(DateTimeOffset now)
    {
        lock (_gate)
        {
            _offset = now - base.GetUtcNow();
        }
    }
}

public sealed record AdvanceClockRequest(double Seconds);

public sealed record SetClockRequest(DateTimeOffset Now);

/// <summary>
/// Test-only endpoints under <c>/test-host/</c>: clock control, running due scheduled actions, and a placeholder for the
/// fixture loader that the conformance suite will need for records with fixed IDs.
/// </summary>
public sealed class FixtureHostModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ControllableClock>();
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(sp => sp.GetRequiredService<ControllableClock>()));
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var testHost = routes.Root.MapGroup("/test-host");
        testHost.MapGet("/clock", (ControllableClock clock) => new { now = clock.GetUtcNow() });
        testHost.MapPost("/clock/advance", (AdvanceClockRequest request, ControllableClock clock) =>
        {
            clock.Advance(TimeSpan.FromSeconds(request.Seconds));
            return new { now = clock.GetUtcNow() };
        });
        testHost.MapPost("/clock/set", (SetClockRequest request, ControllableClock clock) =>
        {
            clock.Set(request.Now);
            return new { now = clock.GetUtcNow() };
        });
        testHost.MapPost("/scheduled-actions/run", async (ScheduledActionRunner runner, CancellationToken ct) =>
            new { processed = await runner.RunDueAsync(ct) });
        testHost.MapPost("/fixtures", () => Results.Json(
            new { code = "not_available", message = "Fixture loading arrives with the conformance suite." },
            statusCode: StatusCodes.Status501NotImplemented));
    }
}
