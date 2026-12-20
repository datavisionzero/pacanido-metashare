using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Discovery;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Settings;
using Metashare.Server.Features.SourceApi;

namespace Metashare.Server.Features.Statistics;

/// <summary>One UTC day of the administration charts. Catalog totals are null for a day without a snapshot.</summary>
public sealed record DashboardDay(
    DateOnly Day,
    int? Videos,
    int? Versions,
    int? Hashes,
    int? People,
    int? Studios,
    int? Members,
    int Registrations,
    int ActiveMembers,
    long ApiRequests,
    long SourceRequests,
    long ContributionRequests,
    long HashChecks,
    long Matches,
    long Misses);

/// <summary>
/// API usage over the chosen range. A batch is one request and each of its items one hash check. The hit rate is
/// matches divided by matches plus misses; failed and deferred checks stay out of it. Null without any answered check.
/// </summary>
public sealed record DashboardApiSummary(
    long Requests, long SourceRequests, long ContributionRequests, long HashChecks, long Matches, long Misses,
    long FailedChecks, double? HitRate, bool HashIndexAvailable);

public sealed record DashboardCatalogSummary(CommunityTotals Current, int? VideosAtStart, int Registrations, int PeakActiveMembers);

/// <summary>Work that waits for a decision. Each item links to its queue.</summary>
public sealed record DashboardBacklog(int Submissions, int ContentReports, int MatchReports);

public sealed record DashboardStorage(long DatabaseBytes, int ImageFiles, long ImageBytes);

/// <summary>A health item: <c>state</c> is <c>ok</c>, <c>attention</c>, <c>failing</c>, or <c>off</c>.</summary>
public sealed record DashboardHealthItem(string Key, string State, string Summary, string Link);

/// <summary>Scheduled background tasks. A task is overdue when it should have run more than five minutes ago.</summary>
public sealed record DashboardTasks(int Pending, int Overdue, int Retrying, IReadOnlyList<DashboardTaskFailure> Failures, DateTimeOffset? LastCompletedAt);

/// <summary>A kind of scheduled task that failed and waits for its retry, with the exception type of its last failure.</summary>
public sealed record DashboardTaskFailure(string Kind, int Count, int MaxAttempts, string? LastError);

public sealed record AdminDashboardView(
    int Range,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<DashboardDay> Days,
    DashboardCatalogSummary Catalog,
    DashboardApiSummary Api,
    DashboardBacklog Backlog,
    DashboardStorage Storage,
    IReadOnlyList<DashboardHealthItem> Health,
    DashboardTasks Tasks,
    DashboardBackup Backup);

/// <summary>
/// The creation time of the last backup that <c>backup create</c> completed, or null when the share was never backed
/// up. After a restore it is the creation time of the restored backup, and <c>Restored</c> says so (decision record
/// 0034 #3). There is no warning threshold: operators schedule backups outside Metashare.
/// </summary>
public sealed record DashboardBackup(DateTimeOffset? LastBackupAt, bool Restored);

/// <summary>
/// The administration dashboard: historical charts over 7, 30, or 365 UTC days, the moderation backlog, storage use,
/// system health, and background tasks. Only Administrators in the web app may read it. It reads aggregate rows only:
/// no hash, request, or per-member usage is part of it.
/// </summary>
public sealed class AdminDashboardService(
    MetashareDbContext db,
    TimeProvider clock,
    CommunityStatisticsService statistics,
    ShareSettingsStore settings,
    ObjectStorageService storage,
    IEnumerable<ISourceCapability> capabilities)
{
    public static readonly IReadOnlyList<int> Ranges = [7, 30, 365];

    public static readonly TimeSpan OverdueAfter = TimeSpan.FromMinutes(5);

    public async Task<AdminDashboardView> GetAsync(Actor actor, int? range, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
        var days = range ?? 30;
        if (!Ranges.Contains(days))
        {
            throw MetashareException.Validation([new FieldError("range", "out_of_range", "Choose 7, 30, or 365 days.")]);
        }

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var from = today.AddDays(1 - days);
        var current = await statistics.TotalsAsync(cancellationToken);

        var snapshots = (await db.QueryAsync("""
            SELECT day, videos, versions, hashes, people, studios, members, active_members
            FROM community_statistics_daily WHERE day BETWEEN @from AND @to
            """, r => (Day: r.GetFieldValue<DateOnly>(0),
                Videos: r.IsDBNull(1) ? (int?)null : r.GetInt32(1),
                Versions: r.IsDBNull(2) ? (int?)null : r.GetInt32(2),
                Hashes: r.IsDBNull(3) ? (int?)null : r.GetInt32(3),
                People: r.IsDBNull(4) ? (int?)null : r.GetInt32(4),
                Studios: r.IsDBNull(5) ? (int?)null : r.GetInt32(5),
                Members: r.IsDBNull(6) ? (int?)null : r.GetInt32(6),
                Active: r.GetInt32(7)), cancellationToken,
            RawSql.Param("from", from), RawSql.Param("to", today))).ToDictionary(s => s.Day);
        var registrations = (await db.QueryAsync("""
            SELECT (created_at AT TIME ZONE 'UTC')::date, count(*)::int FROM members
            WHERE created_at >= @start AND created_at < @end GROUP BY 1
            """, r => (Day: r.GetFieldValue<DateOnly>(0), Count: r.GetInt32(1)), cancellationToken,
            RawSql.Param("start", new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)),
            RawSql.Param("end", new DateTimeOffset(today.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))))
            .ToDictionary(r => r.Day, r => r.Count);
        var usage = (await db.QueryAsync("""
            SELECT day, sum(source_requests)::bigint, sum(contribution_requests)::bigint, sum(hash_checks)::bigint, sum(matches)::bigint, sum(misses)::bigint
            FROM api_usage_totals_daily WHERE day BETWEEN @from AND @to GROUP BY day
            """, r => (Day: r.GetFieldValue<DateOnly>(0), Source: r.GetInt64(1), Contribution: r.GetInt64(2), Checks: r.GetInt64(3), Matches: r.GetInt64(4), Misses: r.GetInt64(5)),
            cancellationToken, RawSql.Param("from", from), RawSql.Param("to", today))).ToDictionary(u => u.Day);

        var series = new List<DashboardDay>(days);
        for (var day = from; day <= today; day = day.AddDays(1))
        {
            snapshots.TryGetValue(day, out var s);
            var live = day == today;
            usage.TryGetValue(day, out var u);
            series.Add(new DashboardDay(
                day,
                live ? current.Videos : s.Videos,
                live ? current.Versions : s.Versions,
                live ? current.Hashes : s.Hashes,
                live ? current.People : s.People,
                live ? current.Studios : s.Studios,
                live ? current.Members : s.Members,
                registrations.GetValueOrDefault(day),
                s.Active,
                u.Source + u.Contribution, u.Source, u.Contribution, u.Checks, u.Matches, u.Misses));
        }

        var matches = series.Sum(d => d.Matches);
        var misses = series.Sum(d => d.Misses);
        var checks = series.Sum(d => d.HashChecks);
        var api = new DashboardApiSummary(
            series.Sum(d => d.ApiRequests), series.Sum(d => d.SourceRequests), series.Sum(d => d.ContributionRequests),
            checks, matches, misses, checks - matches - misses,
            matches + misses == 0 ? null : (double)matches / (matches + misses), HashIndexCapability.IsRegistered(capabilities));
        var catalog = new DashboardCatalogSummary(current, series[0].Videos, series.Sum(d => d.Registrations), series.Max(d => d.ActiveMembers));

        var backlog = (await db.QueryAsync("""
            SELECT
                (SELECT count(*)::int FROM submissions WHERE status = 'pending'),
                (SELECT count(DISTINCT subject_key)::int FROM content_reports WHERE status = 'open'),
                (SELECT count(DISTINCT association_id)::int FROM hash_reports WHERE status = 'open')
            """, r => new DashboardBacklog(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)), cancellationToken)).Single();

        var databaseBytes = (await db.QueryAsync("SELECT pg_database_size(current_database())", r => r.GetInt64(0), cancellationToken)).Single();
        var objectStorage = await storage.GetStatusAsync(actor, cancellationToken);
        var storageView = new DashboardStorage(databaseBytes, objectStorage.Usage.Files, objectStorage.Usage.Bytes);

        var tasks = await TasksAsync(now, cancellationToken);
        var backup = (await db.QueryAsync("""
            SELECT last_backup_at, coalesce(last_backup_at = restored_backup_created_at, false)
            FROM setup_state WHERE id = 1
            """, r => new DashboardBackup(r.IsDBNull(0) ? null : r.GetFieldValue<DateTimeOffset>(0), r.GetBoolean(1)), cancellationToken))
            .SingleOrDefault() ?? new DashboardBackup(null, false);
        var snapshot = await settings.GetAsync(cancellationToken);
        var health = new List<DashboardHealthItem>
        {
            StorageHealth(objectStorage),
            EmailHealth(snapshot),
            TaskHealth(tasks),
        };
        return new AdminDashboardView(days, from, today, series, catalog, api, backlog, storageView, health, tasks, backup);
    }

    private async Task<DashboardTasks> TasksAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var overdueBefore = now - OverdueAfter;
        var counts = (await db.QueryAsync("""
            SELECT
                count(*)::int,
                count(*) FILTER (WHERE due_at < @overdue)::int,
                count(*) FILTER (WHERE attempts > 0)::int,
                (SELECT max(completed_at) FROM scheduled_actions WHERE state = 'done')
            FROM scheduled_actions WHERE state = 'pending'
            """, r => (Pending: r.GetInt32(0), Overdue: r.GetInt32(1), Retrying: r.GetInt32(2),
                Last: r.IsDBNull(3) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(3)),
            cancellationToken, RawSql.Param("overdue", overdueBefore))).Single();
        // The kind and the exception type name only: neither carries member or request data.
        var failures = await db.QueryAsync("""
            SELECT kind, count(*)::int, max(attempts)::int, (array_agg(last_error ORDER BY attempts DESC))[1]
            FROM scheduled_actions WHERE state = 'pending' AND attempts > 0
            GROUP BY kind ORDER BY kind
            """, r => new DashboardTaskFailure(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3)), cancellationToken);
        return new DashboardTasks(counts.Pending, counts.Overdue, counts.Retrying, failures, counts.Last);
    }

    private static DashboardHealthItem StorageHealth(ObjectStorageStatusView status) => status.State switch
    {
        "not_configured" => new("object_storage", "off", "Object storage is not configured. Images are unavailable.", "/admin/storage"),
        "unreachable" => new("object_storage", "failing", "Object storage is unreachable. Uploads fail and images are hidden.", "/admin/storage"),
        "unverified" => new("object_storage", "attention", "The object storage connection has not passed its test.", "/admin/storage"),
        _ => new("object_storage", "ok", "Object storage is available.", "/admin/storage"),
    };

    private static DashboardHealthItem EmailHealth(ShareSettingsSnapshot snapshot)
    {
        if (!ShareSettings.EmailDeliveryConfigured(snapshot))
        {
            return new("email", "off", "Email delivery is off. Members get in-app notices only.", "/admin/settings/email");
        }
        return ShareSettings.EmailDeliveryTested(snapshot)
            ? new("email", "ok", "Email delivery passed its test.", "/admin/settings/email")
            : new("email", "attention", "Email delivery has not passed a test with the current settings.", "/admin/settings/email");
    }

    private static DashboardHealthItem TaskHealth(DashboardTasks tasks)
    {
        if (tasks.Retrying > 0)
        {
            return new("background_tasks", "failing", $"{tasks.Retrying} background {(tasks.Retrying == 1 ? "task is" : "tasks are")} retrying after a failure. See the server log.", "/admin#tasks");
        }
        return tasks.Overdue > 0
            ? new("background_tasks", "attention", $"{tasks.Overdue} background {(tasks.Overdue == 1 ? "task is" : "tasks are")} overdue.", "/admin#tasks")
            : new("background_tasks", "ok", "Background tasks run on time.", "/admin#tasks");
    }
}
