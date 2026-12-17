using Metashare.Server.Data;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Statistics;

/// <summary>
/// Writes the community totals of each finished UTC day into <c>community_statistics_daily</c> once a day, shortly after
/// midnight UTC, and removes daily statistics and per-key API usage older than <see cref="RetainedDays"/>. After downtime it fills every missed
/// day with the totals at restart, which are exact: nothing can be published while the share is down.
/// </summary>
public sealed class StatisticsSnapshotHandler(CommunityStatisticsService statistics, ScheduledActionScheduler scheduler, TimeProvider clock) : IScheduledActionHandler
{
    public const string ActionKind = "statistics_snapshot";
    public const string Subject = "community";

    /// <summary>The dashboard shows up to 365 days; a little more is kept so a year always has complete edges.</summary>
    public const int RetainedDays = 400;

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await SnapshotAsync(db, statistics, now, cancellationToken);
        await ScheduleNextAsync(scheduler, now, cancellationToken);
        return ScheduledActionOutcome.Done;
    }

    /// <summary>Writes the finished days since the last snapshot and prunes old rows. Idempotent.</summary>
    public static async Task SnapshotAsync(MetashareDbContext db, CommunityStatisticsService statistics, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var yesterday = today.AddDays(-1);
        var setup = (await db.QueryAsync("SELECT completed_at FROM setup_state WHERE id = 1 AND completed_at IS NOT NULL",
            r => r.GetFieldValue<DateTimeOffset>(0), cancellationToken)).FirstOrDefault();
        if (setup != default)
        {
            var last = (await db.QueryAsync("SELECT max(day) FROM community_statistics_daily WHERE snapshot_at IS NOT NULL",
                r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), cancellationToken)).Single();
            var first = new[] { DateOnly.FromDateTime(setup.UtcDateTime), last?.AddDays(1) ?? DateOnly.MinValue, today.AddDays(-RetainedDays) }.Max();
            if (first <= yesterday)
            {
                var t = await statistics.TotalsAsync(cancellationToken);
                await db.ExecuteAsync("""
                    INSERT INTO community_statistics_daily
                        (day, videos, versions, hashes, people, studios, categories, genres, tags, sources, members, snapshot_at)
                    SELECT d::date, @videos, @versions, @hashes, @people, @studios, @categories, @genres, @tags, @sources, @members, @now
                    FROM generate_series(@first::date, @last::date, interval '1 day') AS d
                    ON CONFLICT (day) DO UPDATE SET
                        videos = EXCLUDED.videos, versions = EXCLUDED.versions, hashes = EXCLUDED.hashes, people = EXCLUDED.people,
                        studios = EXCLUDED.studios, categories = EXCLUDED.categories, genres = EXCLUDED.genres, tags = EXCLUDED.tags,
                        sources = EXCLUDED.sources, members = EXCLUDED.members, snapshot_at = EXCLUDED.snapshot_at
                    WHERE community_statistics_daily.snapshot_at IS NULL
                    """, cancellationToken,
                    RawSql.Param("videos", t.Videos), RawSql.Param("versions", t.Versions), RawSql.Param("hashes", t.Hashes),
                    RawSql.Param("people", t.People), RawSql.Param("studios", t.Studios), RawSql.Param("categories", t.Categories),
                    RawSql.Param("genres", t.Genres), RawSql.Param("tags", t.Tags), RawSql.Param("sources", t.Sources),
                    RawSql.Param("members", t.Members), RawSql.Param("now", now),
                    RawSql.Param("first", first), RawSql.Param("last", yesterday));
            }
        }
        var cutoff = today.AddDays(-RetainedDays);
        await db.ExecuteAsync("DELETE FROM community_statistics_daily WHERE day < @cutoff", cancellationToken, RawSql.Param("cutoff", cutoff));
        await db.ExecuteAsync("DELETE FROM api_usage_totals_daily WHERE day < @cutoff", cancellationToken, RawSql.Param("cutoff", cutoff));
        // The per-key counts that the API access page shows are kept as long (decision record 0034 #2).
        await db.ExecuteAsync("DELETE FROM api_usage_daily WHERE day < @cutoff", cancellationToken, RawSql.Param("cutoff", cutoff));
    }

    /// <summary>Schedules the run at the next midnight UTC. The day number keeps one action per day.</summary>
    public static Task<int> ScheduleNextAsync(ScheduledActionScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var next = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        var day = (long)(next - DateTimeOffset.UnixEpoch).TotalDays;
        return scheduler.ScheduleAsync(ActionKind, Subject, day, next, cancellationToken: cancellationToken);
    }
}

/// <summary>Makes sure a snapshot run is pending after startup, for example on a new installation or after a restore.</summary>
public sealed class StatisticsSnapshotStartupTask(MetashareDbContext db, ScheduledActionScheduler scheduler, TimeProvider clock) : IStartupTask
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var pending = await db.Set<ScheduledActionEntity>().AnyAsync(
            a => a.Kind == StatisticsSnapshotHandler.ActionKind && a.State == ScheduledActionState.Pending, cancellationToken);
        if (!pending)
        {
            await StatisticsSnapshotHandler.ScheduleNextAsync(scheduler, clock.GetUtcNow(), cancellationToken);
        }
    }
}
