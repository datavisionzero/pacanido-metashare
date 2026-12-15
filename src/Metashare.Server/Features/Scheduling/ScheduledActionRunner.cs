using Metashare.Server.Data;
using Metashare.Server.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Scheduling;

/// <summary>
/// Runs due scheduled actions once each. Each action runs in its own transaction with its row locked by
/// <c>FOR UPDATE SKIP LOCKED</c>, so a second worker never runs the same action. Extended tests call
/// <see cref="RunDueAsync"/> directly after moving the fake clock.
/// </summary>
public sealed class ScheduledActionRunner(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScheduledActionRunner> logger)
{
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    /// <summary>Processes every action that is due now and returns how many were processed.</summary>
    public async Task<int> RunDueAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var handlers = scope.ServiceProvider.GetServices<IScheduledActionHandler>().ToDictionary(h => h.Kind, StringComparer.Ordinal);
        if (handlers.Count == 0)
        {
            return 0;
        }
        var kinds = handlers.Keys.ToArray();
        var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
        var processed = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var now = clock.GetUtcNow();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var due = await db.Set<ScheduledActionEntity>()
                .FromSql($"""
                    SELECT * FROM scheduled_actions
                    WHERE state = 'pending' AND due_at <= {now} AND kind = ANY({kinds})
                    ORDER BY priority DESC, due_at, id
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(cancellationToken);
            if (due.Count == 0)
            {
                break;
            }
            var action = due[0];
            try
            {
                var outcome = await handlers[action.Kind].HandleAsync(action, db, cancellationToken);
                action.Attempts++;
                if (outcome == ScheduledActionOutcome.Postponed)
                {
                    // The handler moved the due time; make sure the loop cannot pick the action again right away.
                    if (action.DueAt <= now)
                    {
                        action.DueAt = now + TimeSpan.FromMinutes(1);
                    }
                }
                else
                {
                    action.State = ScheduledActionState.Done;
                    action.Outcome = outcome == ScheduledActionOutcome.Done ? "done" : "obsolete";
                    action.CompletedAt = now;
                }
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                processed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                var attempts = action.Attempts + 1;
                var delay = TimeSpan.FromMinutes(Math.Min(Math.Pow(2, attempts), MaxRetryDelay.TotalMinutes));
                logger.LogWarning("Scheduled action {ActionId} of kind {Kind} failed with {ExceptionType}; retrying in {Delay}",
                    action.Id, action.Kind, ex.GetType().Name, delay);
                await db.Set<ScheduledActionEntity>()
                    .Where(a => a.Id == action.Id && a.State == ScheduledActionState.Pending)
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(a => a.Attempts, attempts)
                        .SetProperty(a => a.LastError, ex.GetType().Name)
                        .SetProperty(a => a.DueAt, now + delay), CancellationToken.None);
            }
        }
        return processed;
    }
}

/// <summary>Polls for due actions. Disabled with <c>METASHARE_WORKER_ENABLED=false</c>, which extended tests use.</summary>
public sealed class ScheduledActionWorker(ScheduledActionRunner runner, MetashareOptions options, TimeProvider clock, ILogger<ScheduledActionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await runner.RunDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError("The scheduled action worker failed with {ExceptionType}; it will retry", ex.GetType().Name);
            }
            try
            {
                await Task.Delay(options.WorkerPollInterval, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

public sealed class SchedulingModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ScheduledActionRunner>();
        services.AddScoped<ScheduledActionScheduler>();
        services.AddHostedService<ScheduledActionWorker>();
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
    }
}
