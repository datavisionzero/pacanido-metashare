using System.Data.Common;
using Metashare.Server.Data;
using Metashare.Server.Features.Backup;
using Metashare.Server.Features.Scheduling;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Metashare.Server.Features.HashIndex;

/// <summary>
/// Keeps the hash index journal current: the commit step of every transaction, the rebuild of a stale journal at
/// startup and after a restore, and the daily retention. No route reads the journal yet (decision record 0049).
/// </summary>
public sealed class HashIndexModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<HashIndexJournal>();
        services.AddScoped<IStartupTask, HashIndexStartupTask>();
        services.AddScoped<IScheduledActionHandler, HashIndexMaintenanceHandler>();
        services.AddSingleton<IPostRestoreStep, RebuildHashIndexStep>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
    }
}

/// <summary>
/// Runs <see cref="HashIndexJournal.FlushAsync"/> right before a transaction commits. A rolled-back transaction
/// leaves nothing: its pending rows vanish with it.
/// </summary>
public sealed class HashIndexInterceptor(TimeProvider clock) : DbTransactionInterceptor
{
    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is MetashareDbContext db)
        {
            await HashIndexJournal.FlushAsync(db, clock, cancellationToken);
        }
        return result;
    }

    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
    {
        if (eventData.Context is MetashareDbContext db)
        {
            HashIndexJournal.FlushAsync(db, clock, CancellationToken.None).GetAwaiter().GetResult();
        }
        return result;
    }
}

/// <summary>
/// Fills the journal before the server accepts requests when it is stale: on a new share, after the migration that
/// added it, and after catalog data changed outside the application. Also makes sure the daily maintenance is pending.
/// </summary>
public sealed class HashIndexStartupTask(
    MetashareDbContext db, HashIndexJournal journal, ScheduledActionScheduler scheduler, TimeProvider clock, ILogger<HashIndexStartupTask> logger) : IStartupTask
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (await journal.RebuildIfStaleAsync(cancellationToken))
        {
            logger.LogInformation("Rebuilt the hash index journal under a new generation");
        }
        var pending = await db.Set<ScheduledActionEntity>().AsNoTracking()
            .AnyAsync(a => a.Kind == HashIndexMaintenanceHandler.ActionKind && a.State == ScheduledActionState.Pending, cancellationToken);
        if (!pending)
        {
            await HashIndexMaintenanceHandler.ScheduleNextAsync(scheduler, clock.GetUtcNow(), cancellationToken);
        }
    }
}

/// <summary>
/// Once a day, removes journal rows closed more than <see cref="HashIndexJournal.History"/> ago and rebuilds a journal
/// that became stale while the server ran. After downtime the overdue run happens at the next start, like every
/// scheduled action.
/// </summary>
public sealed class HashIndexMaintenanceHandler(HashIndexJournal journal, ScheduledActionScheduler scheduler, TimeProvider clock) : IScheduledActionHandler
{
    public const string ActionKind = "hash_index_maintenance";
    public const string Subject = "hash_index";

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        // Check the state after any concurrent rebuild commits. Pruning must also take the journal lock first,
        // because it deletes closed items before updating the state row and a rebuild takes those locks in reverse.
        await HashIndexJournal.LockAsync(db, cancellationToken);
        if ((await journal.StateAsync(cancellationToken)).Stale)
        {
            await HashIndexJournal.RebuildAsync(db, clock, cancellationToken);
        }
        else
        {
            await journal.PruneAsync(cancellationToken);
        }
        await ScheduleNextAsync(scheduler, clock.GetUtcNow(), cancellationToken);
        return ScheduledActionOutcome.Done;
    }

    /// <summary>Schedules the run at the next 04:30 UTC. The day number keeps one action per day.</summary>
    public static Task<int> ScheduleNextAsync(ScheduledActionScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var next = new DateTimeOffset(now.UtcDateTime.Date.AddHours(4).AddMinutes(30), TimeSpan.Zero);
        if (next <= now)
        {
            next = next.AddDays(1);
        }
        var day = (long)(next - DateTimeOffset.UnixEpoch).TotalDays;
        return scheduler.ScheduleAsync(ActionKind, Subject, day, next, cancellationToken: cancellationToken);
    }
}

/// <summary>
/// A restored share gets a new index generation, so every cursor and checkpoint issued before the restore expires and
/// a library takes a fresh snapshot. The journal is not part of a backup; this step fills it from the restored catalog.
/// </summary>
public sealed class RebuildHashIndexStep(TimeProvider clock) : IPostRestoreStep
{
    public string Name => "rebuild_hash_index";

    public int Order => 1000;

    public async Task RunAsync(PostRestoreContext context, CancellationToken cancellationToken)
    {
        await HashIndexJournal.LockAsync(context.Db, cancellationToken);
        await HashIndexJournal.RebuildAsync(context.Db, clock, cancellationToken);
        var state = await HashIndexJournal.StateAsync(context.Db, cancellationToken);
        context.Report("hashIndexSequence", state.Sequence);
    }
}
