using System.Collections.Concurrent;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data;
using Metashare.Server.Features.Scheduling;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Foundation;

public sealed class ScheduledActionTests(PostgresFixture postgres)
{
    /// <summary>A handler that records what it ran and can be told to fail or to report obsolete subjects.</summary>
    private sealed class RecordingHandler : IScheduledActionHandler
    {
        public ConcurrentQueue<string> Ran { get; } = new();

        public HashSet<string> Failing { get; } = [];

        public HashSet<string> Obsolete { get; } = [];

        public string Kind => "test.reminder";

        public Task<ScheduledActionOutcome> HandleAsync(ScheduledActionEntity action, MetashareDbContext db, CancellationToken cancellationToken)
        {
            if (Failing.Contains(action.SubjectId))
            {
                throw new InvalidOperationException("Simulated failure");
            }
            Ran.Enqueue(action.SubjectId);
            return Task.FromResult(Obsolete.Contains(action.SubjectId) ? ScheduledActionOutcome.Obsolete : ScheduledActionOutcome.Done);
        }
    }

    private static async Task ScheduleAsync(TestShare share, string subject, TimeSpan dueIn, short priority = 0, long revision = 0)
    {
        await using var scope = share.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScheduledActionScheduler>()
            .ScheduleAsync("test.reminder", subject, revision, share.Clock.GetUtcNow() + dueIn, priority);
    }

    [Fact]
    public async Task Due_actions_run_once_in_order_of_consequence()
    {
        var handler = new RecordingHandler();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.AddSingleton<IScheduledActionHandler>(handler),
        });
        await ScheduleAsync(share, "reminder", TimeSpan.FromHours(24));
        await ScheduleAsync(share, "closure", TimeSpan.FromHours(48), priority: 10);
        await ScheduleAsync(share, "closure", TimeSpan.FromHours(48), priority: 10);

        Assert.Equal(0, await share.RunDueActionsAsync());

        // After downtime both are overdue: the more consequential action runs first. The share's own daily audit
        // retention run is due as well and is left out of the counts.
        share.Clock.Advance(TimeSpan.FromHours(49));
        await share.RunDueActionsAsync();
        Assert.Equal(["closure", "reminder"], handler.Ran);
        Assert.Equal(0, await share.RunDueActionsAsync());
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM scheduled_actions WHERE state = 'done' AND kind LIKE 'test.%'"));
    }

    [Fact]
    public async Task Cancelled_actions_never_run_and_failures_are_retried_later()
    {
        var handler = new RecordingHandler();
        handler.Failing.Add("flaky");
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.AddSingleton<IScheduledActionHandler>(handler),
        });
        await ScheduleAsync(share, "cancelled", TimeSpan.FromMinutes(1));
        await ScheduleAsync(share, "flaky", TimeSpan.FromMinutes(1));
        await using (var scope = share.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ScheduledActionScheduler>().CancelAsync("test.reminder", "cancelled");
        }

        share.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, await share.RunDueActionsAsync());
        Assert.Empty(handler.Ran);
        Assert.Equal("InvalidOperationException", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT last_error FROM scheduled_actions WHERE subject_id = 'flaky'"));

        handler.Failing.Clear();
        share.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, await share.RunDueActionsAsync());
        Assert.Equal(["flaky"], handler.Ran);
        Assert.Equal("cancelled", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT state FROM scheduled_actions WHERE subject_id = 'cancelled'"));
    }

    [Fact]
    public async Task Competing_runners_process_each_action_once()
    {
        var handler = new RecordingHandler();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.AddSingleton<IScheduledActionHandler>(handler),
        });
        for (var i = 0; i < 20; i++)
        {
            await ScheduleAsync(share, $"subject{i}", TimeSpan.FromMinutes(1));
        }
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var processed = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => share.RunDueActionsAsync()));
        Assert.Equal(20, processed.Sum());
        Assert.Equal(20, handler.Ran.Distinct().Count());
        Assert.Equal(20, handler.Ran.Count);
    }
}
