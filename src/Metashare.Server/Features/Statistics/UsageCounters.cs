using System.Collections.Concurrent;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Npgsql;

namespace Metashare.Server.Features.Statistics;

/// <summary>
/// The share-wide API usage per day in <c>api_usage_totals_daily</c>. The Metadata Source API writes it together with
/// the key aggregate in <see cref="SourceApi.UsageRecorder"/>; this class counts Contribution API requests.
/// </summary>
public sealed class ApiUsageTotals(NpgsqlDataSource dataSource, TimeProvider clock, ILogger<ApiUsageTotals> logger)
{
    /// <summary>The number of rows per day that parallel requests spread over.</summary>
    public const int Slots = 16;

    public static short NextSlot() => (short)Random.Shared.Next(Slots);

    public async Task RecordContributionRequestAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var command = dataSource.CreateCommand("""
                INSERT INTO api_usage_totals_daily (day, slot, contribution_requests) VALUES ($1, $2, 1)
                ON CONFLICT (day, slot) DO UPDATE SET contribution_requests = api_usage_totals_daily.contribution_requests + 1
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) });
            command.Parameters.Add(new NpgsqlParameter { Value = NextSlot() });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            // Statistics never fail a request. The message carries no request data.
            logger.LogWarning("Could not record API usage: {ExceptionType}", ex.GetType().Name);
        }
    }
}

/// <summary>
/// Counts every authenticated Contribution API request once, whatever its outcome, after the handler finished or
/// failed. It runs inside the key filter, so requests without a valid key or refused by the daily allowance count
/// nowhere, as in the Metadata Source API.
/// </summary>
public sealed class ContributionUsageFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var services = context.HttpContext.RequestServices;
        try
        {
            return await next(context);
        }
        finally
        {
            if (services.GetRequiredService<RequestActor>().Actor is { ApiKeyId: not null })
            {
                await services.GetRequiredService<ApiUsageTotals>().RecordContributionRequestAsync(CancellationToken.None);
            }
        }
    }
}

/// <summary>
/// Counts each member at most once per UTC day as active, when they use the web app with a full session or an API with
/// a key. The member row keeps only the last active day; the daily row keeps only the count. No history of a member's
/// days exists. A process-wide set skips the database for members already counted today.
/// </summary>
public sealed class MemberActivity(NpgsqlDataSource dataSource, TimeProvider clock, ILogger<MemberActivity> logger)
{
    private readonly ConcurrentDictionary<Guid, DateOnly> _counted = new();
    private DateOnly _day;

    public async Task RecordAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today != _day)
        {
            _counted.Clear();
            _day = today;
        }
        if (_counted.TryGetValue(memberId, out var day) && day == today)
        {
            return;
        }
        try
        {
            await using var command = dataSource.CreateCommand("""
                WITH marked AS (
                    UPDATE members SET last_active_on = $1
                    WHERE id = $2 AND status <> 'deleted' AND (last_active_on IS NULL OR last_active_on < $1)
                    RETURNING 1
                )
                INSERT INTO community_statistics_daily (day, active_members)
                SELECT $1, 1 FROM marked
                ON CONFLICT (day) DO UPDATE SET active_members = community_statistics_daily.active_members + 1
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = today });
            command.Parameters.Add(new NpgsqlParameter { Value = memberId });
            await command.ExecuteNonQueryAsync(cancellationToken);
            _counted[memberId] = today;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            logger.LogWarning("Could not record member activity: {ExceptionType}", ex.GetType().Name);
        }
    }

    /// <summary>Forgets a member, for example after final deletion.</summary>
    public void Forget(Guid memberId) => _counted.TryRemove(memberId, out _);
}

/// <summary>Records the member of a web session or an API key as active today, after the handler ran.</summary>
public sealed class MemberActivityFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var services = context.HttpContext.RequestServices;
        var current = services.GetRequiredService<RequestActor>();
        // A session that still needs the second factor or a restricted session has no actor and does not count.
        if (current.Actor is { } actor && current.Restriction is null)
        {
            await services.GetRequiredService<MemberActivity>().RecordAsync(actor.MemberId, CancellationToken.None);
        }
        return result;
    }
}

/// <summary>Clears the last active day at final deletion. The daily counts keep no member reference.</summary>
public sealed class StatisticsLifecycleHandler(MetashareDbContext db, MemberActivity activity) : IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Core.Members.Role previousRole, Core.Members.Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.ExecuteAsync("UPDATE members SET last_active_on = NULL WHERE id = @id", cancellationToken, RawSql.Param("id", memberId));
        activity.Forget(memberId);
    }
}
