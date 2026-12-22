using System.Diagnostics;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// The recheck of open submissions after a publication has a bounded cost inside the publication transaction (decision
/// record 0031, proposed decision 5). A publication rechecks at most <see cref="OpenSubmissionRecheck.InlineLimit"/>
/// affected submissions itself and leaves a durable recheck for the rest, including submissions another transaction
/// holds. After the worker has run, every open submission carries exactly the issues a fresh full evaluation finds.
/// </summary>
public sealed class RecheckCostTests(PostgresFixture postgres, ITestOutputHelper output)
{
    [Fact]
    [Trait("Case", "M6-08")]
    public async Task Approval_cost_does_not_grow_with_the_number_of_similar_pending_submissions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await M2Scenario.SetSettingAsync(share, "contributions.max_open_submissions", "1000");
        var submitted = new List<Guid>();
        async Task SubmitUpTo(int count)
        {
            while (submitted.Count < count)
            {
                var i = submitted.Count;
                // Vary an alphanumeric code so the titles still match. Standalone episode numbers distinguish videos.
                submitted.Add(await (i % 2 == 0 ? world.Carla : world.Cleo).SubmitForReviewAsync(
                    M2Scenario.Create("v", "video", new { title = $"Harbour lights at dawn T{i:000}" }, "A different recording session.")));
            }
        }
        using var statements = new StatementCounter(share.Database.Name);
        var approved = 0;
        async Task<(long Statements, long Milliseconds)> ApproveNext()
        {
            statements.Reset();
            var watch = Stopwatch.StartNew();
            await world.Admin.ApproveAsync(submitted[approved++], 1);
            return (statements.Count, watch.ElapsedMilliseconds);
        }

        // Three approvals with about 15 similar pending submissions, then three with about 150: ten times as many.
        await SubmitUpTo(18);
        var small = new[] { await ApproveNext(), await ApproveNext(), await ApproveNext() };
        await SubmitUpTo(156);
        var large = new[] { await ApproveNext(), await ApproveNext(), await ApproveNext() };
        output.WriteLine($"~15 similar: {string.Join(", ", small)}; ~150 similar: {string.Join(", ", large)} (statements, ms)");

        // Before the bound, every similar pending submission cost about 20 statements inside the approval.
        Assert.True(large.Max(a => a.Statements) <= small.Max(a => a.Statements) * 5 / 4 + 25,
            $"Statements per approval grew from {small.Max(a => a.Statements)} to {large.Max(a => a.Statements)}.");
        var smallMedian = small.Select(a => a.Milliseconds).Order().ElementAt(1);
        var largeMedian = large.Select(a => a.Milliseconds).Order().ElementAt(1);
        Assert.True(largeMedian <= smallMedian * 3 + 400, $"The median approval took {smallMedian} ms with ~15 and {largeMedian} ms with ~150 similar pending submissions.");

        // The rest were deferred durably, one recheck per submission after the worker merges the requests.
        Assert.True(await ReviewScenario.CountAsync(share, $"SELECT count(DISTINCT subject_id) FROM scheduled_actions WHERE kind = '{OpenSubmissionRecheck.DeferredKind}' AND state = 'pending'") > 100);
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM scheduled_actions WHERE kind = '{OpenSubmissionRecheck.DeferredKind}' AND state = 'pending'"));
        Assert.Equal(0, await IssuesDifferingFromFreshEvaluationAsync(share));
        Assert.True(await ReviewScenario.CountAsync(share, "SELECT count(*) FROM submissions WHERE status = 'pending' AND manual_review_requirement = 'conflict_found'") > 100);
    }

    [Fact]
    [Trait("Case", "M6-08")]
    public async Task A_submission_locked_by_another_transaction_still_learns_of_the_publication()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Lantern harbour" }));

        // Another transaction holds the submission row while a matching record is published: the publication skips
        // the row instead of waiting for it.
        await using (var holder = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await holder.OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var lockRow = new NpgsqlCommand($"SELECT id FROM submissions WHERE id = '{id:D}' FOR UPDATE", holder, transaction))
            {
                await lockRow.ExecuteScalarAsync();
            }
            await world.Admin.PublishDirectlyAsync(M2Scenario.Create("x", "video", new { title = "Lantern harbour" }));
            await transaction.RollbackAsync();
        }
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, id));

        // The skipped submission learns of the publication as soon as the worker runs, long before its timer.
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/conflict_found", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, id));
        Assert.Single(await world.Carla.NoticesAsync("submission_conflict", id));
        Assert.Equal("explanation_required", (await world.Carla.OwnAsync(id))["issues"]!["issues"]![0]!["code"]!.GetValue<string>());
    }

    private static async Task<int> IssuesDifferingFromFreshEvaluationAsync(TestShare share)
    {
        await using var scope = share.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
        var recheck = scope.ServiceProvider.GetRequiredService<OpenSubmissionRecheck>();
        var differing = 0;
        foreach (var submission in await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Status == SubmissionStatuses.Pending).ToListAsync())
        {
            var fresh = (await recheck.FindIssuesAsync(submission, CancellationToken.None)).Select(i => i.Code).Order();
            var stored = OpenSubmissionRecheck.ViewOf(submission)?.Issues.Select(i => i.Code).Order() ?? Enumerable.Empty<string>();
            if (!fresh.SequenceEqual(stored))
            {
                differing++;
            }
        }
        return differing;
    }

    /// <summary>Counts the SQL statements Npgsql runs against one database, from its tracing activities.</summary>
    private sealed class StatementCounter : IDisposable
    {
        private readonly ActivityListener _listener;
        private long _count;

        public StatementCounter(string database)
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    if (activity.Tags.Any(t => t.Value == database))
                    {
                        Interlocked.Increment(ref _count);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public long Count => Interlocked.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public void Dispose() => _listener.Dispose();
    }
}
