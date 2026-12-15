using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Features.Settings;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Audit;

/// <summary>The audit log: the write service, the Administrator-only read endpoint, and daily retention cleanup.</summary>
public sealed class AuditModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<AuditLog>();
        services.AddScoped<AuditQueries>();
        services.AddScoped<IScheduledActionHandler, AuditRetentionHandler>();
        services.AddScoped<IStartupTask, AuditRetentionStartupTask>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        routes.Web.MapGet("/admin/audit", (
            string? category, string? action, string? outcome, string? actor, string? subjectType, string? subjectId,
            DateTimeOffset? from, DateTimeOffset? to, string? cursor, int? limit, string? account,
            RequestActor current, AuditQueries audit, CancellationToken ct) =>
            audit.ListAsync(current.Require(), new AuditFilter(category, action, outcome, actor, subjectType, subjectId, from, to, cursor, limit, account), ct));
    }
}

/// <summary>
/// Deletes entries older than the retention period once a day and schedules the next run. The read side hides
/// expired entries as well, so visibility never depends on cleanup having run.
/// </summary>
public sealed class AuditRetentionHandler(ShareSettingsStore settings, ScheduledActionScheduler scheduler, TimeProvider clock) : IScheduledActionHandler
{
    public const string ActionKind = "audit_retention";
    public const string Subject = "audit_log";

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var retention = (await settings.GetAsync(cancellationToken)).Get(ShareSettings.AuditRetentionDays);
        var cutoff = now.AddDays(-retention);
        await db.Set<AuditEntryEntity>().Where(e => e.OccurredAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        await ScheduleNextAsync(scheduler, now, cancellationToken);
        return ScheduledActionOutcome.Done;
    }

    /// <summary>Schedules the run at the next midnight UTC. The day number keeps one action per day.</summary>
    public static Task<int> ScheduleNextAsync(ScheduledActionScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var next = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        var day = (long)(next - DateTimeOffset.UnixEpoch).TotalDays;
        return scheduler.ScheduleAsync(ActionKind, Subject, day, next, cancellationToken: cancellationToken);
    }
}

/// <summary>Makes sure a retention run is pending after startup, for example on a new installation or after a restore.</summary>
public sealed class AuditRetentionStartupTask(MetashareDbContext db, ScheduledActionScheduler scheduler, TimeProvider clock) : IStartupTask
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var pending = await db.Set<ScheduledActionEntity>().AnyAsync(
            a => a.Kind == AuditRetentionHandler.ActionKind && a.State == ScheduledActionState.Pending, cancellationToken);
        if (!pending)
        {
            await AuditRetentionHandler.ScheduleNextAsync(scheduler, clock.GetUtcNow(), cancellationToken);
        }
    }
}
