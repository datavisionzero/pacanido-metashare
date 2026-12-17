using System.Globalization;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql;

namespace Metashare.Server.Features.ApiAllowance;

/// <summary>One member's request count of the current UTC day. A request of a later day starts the count again.</summary>
public sealed class ApiRequestAllowanceEntity
{
    public Guid MemberId { get; set; }

    public DateOnly Day { get; set; }

    public int Requests { get; set; }
}

internal sealed class ApiRequestAllowanceEntityConfiguration : IEntityTypeConfiguration<ApiRequestAllowanceEntity>
{
    public void Configure(EntityTypeBuilder<ApiRequestAllowanceEntity> builder)
    {
        builder.ToTable("api_request_allowance");
        builder.HasKey(a => a.MemberId);
    }
}

/// <summary>Today's allowance of a member as the API access page and the response headers show it.</summary>
/// <param name="Limit">The current limit of the member's role. Zero means the role has no API access.</param>
/// <param name="Used">Authenticated requests counted today.</param>
/// <param name="Remaining">Requests left today, never negative.</param>
/// <param name="ResetsAt">The next midnight UTC, when the count starts again.</param>
public sealed record ApiAllowanceStatus(int Limit, int Used, int Remaining, DateTimeOffset ResetsAt);

/// <summary>
/// The daily API request limit (vision: daily API request limit; decision record 0023). Every authenticated request to
/// either bearer API costs one, whatever its outcome, and is counted against the member's single counter before the
/// handler runs. The increment and the comparison with the current role limit happen in one PostgreSQL statement, so
/// parallel requests through several keys never exceed the limit. Web sessions never reach this check.
/// </summary>
public sealed class DailyApiAllowance(NpgsqlDataSource dataSource, ShareSettingsStore settings, TimeProvider clock) : IApiRequestCheck
{
    public const string LimitHeader = "X-RateLimit-Limit";
    public const string RemainingHeader = "X-RateLimit-Remaining";
    public const string ResetHeader = "X-RateLimit-Reset";

    /// <summary>The allowance reported in the headers of this request after the atomic increment.</summary>
    public ApiAllowanceStatus? CountedRequest { get; private set; }

    /// <summary>Runs after the key, owner, and account checks, before any operation-specific work.</summary>
    public int Order => 100;

    public async ValueTask<AccessDenial?> CheckAsync(Actor actor, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var resetsAt = NextReset(now);
        var limit = await LimitForAsync(actor.Role, cancellationToken);
        if (limit == 0)
        {
            AddHeaders(httpContext, new ApiAllowanceStatus(0, 0, 0, resetsAt));
            return new AccessDenial(ErrorKind.Forbidden, "api_access_disabled",
                "API access is switched off for your role on this share. The web app stays available.");
        }

        // The row's day moves forward with the first request of a new day, which starts the count at one. Within the
        // same day the count rises only while it is below the limit; the row lock of ON CONFLICT serializes parallel
        // requests, and the condition is evaluated against the latest committed count.
        await using var command = dataSource.CreateCommand("""
            INSERT INTO api_request_allowance AS a (member_id, day, requests) VALUES ($1, $2, 1)
            ON CONFLICT (member_id) DO UPDATE SET
                day = EXCLUDED.day,
                requests = CASE WHEN a.day = EXCLUDED.day THEN a.requests + 1 ELSE 1 END
            WHERE a.day <> EXCLUDED.day OR a.requests < $3
            RETURNING requests
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = actor.MemberId });
        command.Parameters.Add(new NpgsqlParameter { Value = today });
        command.Parameters.Add(new NpgsqlParameter { Value = limit });
        var counted = await command.ExecuteScalarAsync(cancellationToken);
        if (counted is int used)
        {
            CountedRequest = new ApiAllowanceStatus(limit, used, Math.Max(0, limit - used), resetsAt);
            AddHeaders(httpContext, CountedRequest);
            return null;
        }

        AddHeaders(httpContext, new ApiAllowanceStatus(limit, limit, 0, resetsAt));
        return new AccessDenial(ErrorKind.TooManyRequests, "daily_limit_reached",
            $"The daily API allowance of {limit.ToString("N0", CultureInfo.InvariantCulture)} requests is used up. It resets at midnight UTC. The web app stays available.")
        {
            RetryAfterSeconds = SecondsUntil(now, resetsAt),
        };
    }

    /// <summary>Today's usage of a member, for the API access page. Reads only; costs no request.</summary>
    public async Task<ApiAllowanceStatus> StatusAsync(Guid memberId, Role role, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var limit = await LimitForAsync(role, cancellationToken);
        await using var command = dataSource.CreateCommand("SELECT requests FROM api_request_allowance WHERE member_id = $1 AND day = $2");
        command.Parameters.Add(new NpgsqlParameter { Value = memberId });
        command.Parameters.Add(new NpgsqlParameter { Value = today });
        var used = await command.ExecuteScalarAsync(cancellationToken) is int count ? count : 0;
        return new ApiAllowanceStatus(limit, used, Math.Max(0, limit - used), NextReset(now));
    }

    public static DateTimeOffset NextReset(DateTimeOffset now) =>
        new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1);

    private async Task<int> LimitForAsync(Role role, CancellationToken cancellationToken) =>
        (await settings.GetAsync(cancellationToken)).Get(ShareSettings.DailyApiLimit(role));

    private static int SecondsUntil(DateTimeOffset now, DateTimeOffset then) => Math.Max(1, (int)Math.Ceiling((then - now).TotalSeconds));

    /// <summary>
    /// Adds the allowance headers once the response starts, so they survive the error handler, which clears headers
    /// before writing an error body. The reset is the next midnight UTC in Unix seconds.
    /// </summary>
    private static void AddHeaders(HttpContext httpContext, ApiAllowanceStatus status)
    {
        var response = httpContext.Response;
        response.OnStarting(() =>
        {
            response.Headers[LimitHeader] = status.Limit.ToString(CultureInfo.InvariantCulture);
            response.Headers[RemainingHeader] = status.Remaining.ToString(CultureInfo.InvariantCulture);
            response.Headers[ResetHeader] = status.ResetsAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        });
    }
}

/// <summary>Final account deletion removes the member's counter with their other account data.</summary>
public sealed class ApiAllowanceLifecycleHandler(MetashareDbContext db) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>A role change keeps the day's usage; the next request compares it with the new role's limit.</summary>
    public Task OnRoleChangedAsync(Guid memberId, Role previousRole, Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken) =>
        db.Set<ApiRequestAllowanceEntity>().Where(a => a.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
}

public sealed class ApiAllowanceModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<DailyApiAllowance>();
        services.AddScoped<IApiRequestCheck>(sp => sp.GetRequiredService<DailyApiAllowance>());
        services.AddScoped<IMemberLifecycleHandler, ApiAllowanceLifecycleHandler>();
        services.AddSingleton(new SettingsGroup("api_access", "API access", 70, [.. ShareSettings.DailyApiLimits]));
    }

    public void MapEndpoints(MetashareRoutes routes) =>
        routes.Web.MapGet("/account/api-usage", async (RequestActor current, DailyApiAllowance allowance, CancellationToken ct) =>
        {
            var actor = current.Require();
            actor.RequireWeb();
            return await allowance.StatusAsync(actor.MemberId, actor.Role, ct);
        });
}
