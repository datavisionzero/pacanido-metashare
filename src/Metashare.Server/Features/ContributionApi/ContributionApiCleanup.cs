using Metashare.Server.Data;
using Metashare.Server.Features.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// Removes expired operation receipts (kept 24 hours) and submission events older than the checkpoint window plus a
/// day, once a day. Receipts hold only identifiers and outcomes, so nothing else needs erasing.
/// </summary>
public sealed class ContributionApiCleanupHandler(ScheduledActionScheduler scheduler, TimeProvider clock) : IScheduledActionHandler
{
    public const string ActionKind = "contribution_api_cleanup";
    public const string Subject = "contribution_api";

    public string Kind => ActionKind;

    public async Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await OperationReceipts.PruneAsync(db, now, cancellationToken);
        await SubmissionFeed.PruneAsync(db, now, cancellationToken);
        await ScheduleNextAsync(scheduler, now, cancellationToken);
        return ScheduledActionOutcome.Done;
    }

    /// <summary>Schedules the cleanup at the next 04:00 UTC. The day number keeps one action per day.</summary>
    public static Task<int> ScheduleNextAsync(ScheduledActionScheduler scheduler, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var next = new DateTimeOffset(now.UtcDateTime.Date.AddHours(4), TimeSpan.Zero);
        if (next <= now)
        {
            next = next.AddDays(1);
        }
        var day = (long)(next - DateTimeOffset.UnixEpoch).TotalDays;
        return scheduler.ScheduleAsync(ActionKind, Subject, day, next, cancellationToken: cancellationToken);
    }
}

/// <summary>Makes sure the daily cleanup is pending after startup, for example after a restore.</summary>
public sealed class ContributionApiCleanupStartupTask(MetashareDbContext db, ScheduledActionScheduler scheduler, TimeProvider clock) : IStartupTask
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var pending = await db.Set<ScheduledActionEntity>().AsNoTracking()
            .AnyAsync(a => a.Kind == ContributionApiCleanupHandler.ActionKind && a.State == ScheduledActionState.Pending, cancellationToken);
        if (!pending)
        {
            await ContributionApiCleanupHandler.ScheduleNextAsync(scheduler, clock.GetUtcNow(), cancellationToken);
        }
    }
}

/// <summary>Final account deletion removes the member's operation receipts and status journal with their other account data.</summary>
public sealed class ContributionApiLifecycleHandler(MetashareDbContext db) : Members.IMemberLifecycleHandler
{
    public Task OnSuspendedAsync(Guid memberId, Members.SuspensionWorkPolicy policy, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnRoleChangedAsync(Guid memberId, Core.Members.Role previousRole, Core.Members.Role newRole, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task OnDeletionRequestedAsync(Guid memberId, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task OnDeletedAsync(Guid memberId, CancellationToken cancellationToken)
    {
        await db.Set<ApiOperationReceiptEntity>().Where(r => r.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<Contributions.SubmissionEventEntity>().Where(e => e.MemberId == memberId).ExecuteDeleteAsync(cancellationToken);
    }
}
