using Metashare.Server.Features.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql;

namespace Metashare.Server.Features.SourceApi;

public sealed class ApiUsageDailyEntity
{
    public DateOnly Day { get; set; }

    public string ApiKeyId { get; set; } = "";

    public Guid MemberId { get; set; }

    public long Requests { get; set; }

    public long HashChecks { get; set; }

    public long Matches { get; set; }

    public long Misses { get; set; }
}

internal sealed class ApiUsageDailyEntityConfiguration : IEntityTypeConfiguration<ApiUsageDailyEntity>
{
    public void Configure(EntityTypeBuilder<ApiUsageDailyEntity> builder)
    {
        builder.ToTable("api_usage_daily");
        builder.HasKey(u => new { u.Day, u.ApiKeyId });
    }
}

/// <summary>
/// The counts of one Metadata Source API request. A batch is one request and one hash check per item. Only matches and
/// misses form the hit rate; failed and deferred items stay out of it. No hash is ever part of a tally.
/// </summary>
public sealed class UsageTally
{
    public int HashChecks { get; set; }

    public int Matches { get; set; }

    public int Misses { get; set; }
}

/// <summary>
/// Records one usage row per authenticated source API request in the daily aggregate of its key, after the handler
/// finished or failed. Runs inside the key authentication filter, so anonymous and rejected requests count nowhere.
/// </summary>
public sealed class UsageFilter : IEndpointFilter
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
            if (services.GetRequiredService<RequestActor>().Actor is { ApiKeyId: { } keyId } actor)
            {
                await services.GetRequiredService<UsageRecorder>()
                    .RecordAsync(keyId, actor.MemberId, services.GetRequiredService<UsageTally>(), CancellationToken.None);
            }
        }
    }
}

public sealed class UsageRecorder(NpgsqlDataSource dataSource, TimeProvider clock, ILogger<UsageRecorder> logger)
{
    public async Task RecordAsync(string apiKeyId, Guid memberId, UsageTally tally, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = dataSource.CreateCommand("""
                INSERT INTO api_usage_daily (day, api_key_id, member_id, requests, hash_checks, matches, misses)
                VALUES ($1, $2, $3, 1, $4, $5, $6)
                ON CONFLICT (day, api_key_id) DO UPDATE SET
                    requests = api_usage_daily.requests + 1,
                    hash_checks = api_usage_daily.hash_checks + EXCLUDED.hash_checks,
                    matches = api_usage_daily.matches + EXCLUDED.matches,
                    misses = api_usage_daily.misses + EXCLUDED.misses
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) });
            command.Parameters.Add(new NpgsqlParameter { Value = apiKeyId });
            command.Parameters.Add(new NpgsqlParameter { Value = memberId });
            command.Parameters.Add(new NpgsqlParameter { Value = (long)tally.HashChecks });
            command.Parameters.Add(new NpgsqlParameter { Value = (long)tally.Matches });
            command.Parameters.Add(new NpgsqlParameter { Value = (long)tally.Misses });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            // Usage statistics must never fail a request. The message carries no request data.
            logger.LogWarning("Could not record API usage: {ExceptionType}", ex.GetType().Name);
        }
    }
}
