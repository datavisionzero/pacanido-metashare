using Metashare.Server.Features.Catalog;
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

public sealed record ArmRecordIdsRequest(Dictionary<string, string>? Ids);

/// <summary>
/// Test-only endpoints under <c>/test-host/</c>: clock control, running due scheduled actions, and the fixture loader
/// that gives records of the pacanido conformance fixture their fixed IDs (<see cref="FixtureRecordIds"/>).
/// </summary>
public sealed class FixtureHostModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ControllableClock>();
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(sp => sp.GetRequiredService<ControllableClock>()));
        services.AddSingleton<FixtureRecordIds>();
        services.Replace(ServiceDescriptor.Singleton<IRecordIdSource>(sp => sp.GetRequiredService<FixtureRecordIds>()));
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var testHost = routes.Root.MapGroup("/test-host");
        // Lets a test runner confirm that the server answering on a port is the process it started. Two suites that
        // run at the same time choose from the same port range, and a readiness probe alone cannot tell them apart.
        testHost.MapGet("/instance", () =>
            new { instance = Environment.GetEnvironmentVariable("METASHARE_TEST_HOST_INSTANCE") ?? "" });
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
        // Arms fixed record IDs for the next publication; the records themselves are created through the web API.
        testHost.MapPost("/fixtures/record-ids", (ArmRecordIdsRequest request, FixtureRecordIds ids) =>
            ids.Arm(request.Ids ?? []) is { } error
                ? Results.Json(new { code = "invalid_fixture_ids", message = error }, statusCode: StatusCodes.Status400BadRequest)
                : Results.NoContent());
    }
}
