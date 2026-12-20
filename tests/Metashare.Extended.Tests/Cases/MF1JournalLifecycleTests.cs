using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data;
using Metashare.Server.Features.HashIndex;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// MF1-05 to MF1-07, the life of the hash index journal (decision record 0049): a changed confirmation threshold and a
/// restore start a new generation, closed rows leave after 30 days, and a journal that fell behind the catalog is
/// marked stale and rebuilt at the next start or the next daily maintenance.
/// </summary>
public sealed class MF1JournalLifecycleTests(PostgresFixture postgres)
{
    private static Task<long> PendingMaintenanceAsync(TestShare share) =>
        DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM scheduled_actions WHERE kind = 'hash_index_maintenance' AND state = 'pending'");

    [Fact]
    [Trait("Case", "MF1-05")]
    public async Task A_changed_confirmation_threshold_recomputes_every_confidence_and_starts_a_new_generation()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Signal study" }),
            M2Scenario.Create("b", "video", new { title = "Harbor at dawn" }));
        var (a, b) = (ids["a"], ids["b"]);
        var byContributor = await world.Carla.AddVersionAsync(a, HashScenario.Hash(301));
        var byAdministrator = await world.Admin.AddVersionAsync(b, HashScenario.Hash(302));
        await world.Cleo.ConfirmAsync(a, byContributor);
        var before = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.Equal($"{byContributor}={HashScenario.Hash(301)}:exact", await HashIndexScenario.ItemAsync(share, a));

        // Two confirmations are required now: the Contributor's match turns probable, the Administrator's stays exact.
        await world.Admin.SetMinimumConfirmationsAsync(2);
        var raised = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.NotEqual(before.Generation, raised.Generation);
        Assert.Equal(raised.Sequence, raised.FloorSequence);
        Assert.True(raised.Sequence > before.Sequence);
        Assert.Equal($"{byContributor}={HashScenario.Hash(301)}:probable", await HashIndexScenario.ItemAsync(share, a));
        Assert.Equal($"{byAdministrator}={HashScenario.Hash(302)}:exact", await HashIndexScenario.ItemAsync(share, b));
        // The old generation's history is gone: only the current rows remain.
        Assert.Equal(0L, await HashIndexScenario.RowsAsync(share, "to_seq IS NOT NULL"));

        // Storing the same value again changes nothing. Another setting never starts a generation.
        await world.Admin.SetMinimumConfirmationsAsync(2);
        await world.Admin.SetRetentionDaysAsync(30);
        Assert.Equal(raised, await HashIndexScenario.AssertCurrentAsync(share));

        // Lowering it again is another generation with the earlier confidence.
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var lowered = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.NotEqual(raised.Generation, lowered.Generation);
        Assert.Equal($"{byContributor}={HashScenario.Hash(301)}:exact", await HashIndexScenario.ItemAsync(share, a));
    }

    [Fact]
    [Trait("Case", "MF1-06")]
    public async Task Closed_rows_leave_after_thirty_days_and_the_current_index_stays()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" })))["v"];
        await world.Admin.AddVersionAsync(video, HashScenario.Hash(401));
        var origin = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.Equal(1L, await PendingMaintenanceAsync(share));

        // The first row is closed on day 0 and the second on day 2.
        await world.Admin.AddVersionAsync(video, HashScenario.Hash(402));
        await share.AdvanceAsync(TimeSpan.FromDays(2), world.Admin);
        await world.Admin.AddVersionAsync(video, HashScenario.Hash(403));
        var current = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.Equal(origin.Sequence + 2, current.Sequence);
        Assert.Equal(2L, await HashIndexScenario.RowsAsync(share, "to_seq IS NOT NULL"));
        var index = await HashIndexScenario.CurrentAsync(share);

        // Day 29: both closed rows are younger than 30 days.
        share.Clock.Advance(TimeSpan.FromDays(27));
        await share.RunDueActionsAsync();
        Assert.Equal(2L, await HashIndexScenario.RowsAsync(share, "to_seq IS NOT NULL"));
        Assert.Equal(origin.FloorSequence, (await HashIndexScenario.StateAsync(share)).FloorSequence);
        Assert.Single(await HashIndexScenario.SnapshotAsync(share, origin.Sequence));

        // Day 31: the row closed on day 0 is gone and the floor is its last sequence. The row closed 29 days ago stays.
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal(1L, await HashIndexScenario.RowsAsync(share, "to_seq IS NOT NULL"));
        var pruned = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.Equal((origin.Generation, current.Sequence, origin.Sequence + 1), (pruned.Generation, pruned.Sequence, pruned.FloorSequence));
        Assert.Equal(index, await HashIndexScenario.CurrentAsync(share));
        Assert.Equal(index, await HashIndexScenario.SnapshotAsync(share, pruned.Sequence));
        Assert.Single(await HashIndexScenario.ChangesAsync(share, pruned.FloorSequence, pruned.Sequence));

        // After downtime the overdue run happens once at the next start, and the next one is scheduled.
        share.Clock.Advance(TimeSpan.FromDays(40));
        await share.RestartAsync();
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await HashIndexScenario.RowsAsync(share, "to_seq IS NOT NULL"));
        var late = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.Equal((origin.Generation, current.Sequence, current.Sequence), (late.Generation, late.Sequence, late.FloorSequence));
        Assert.Equal(index, await HashIndexScenario.CurrentAsync(share));
        Assert.Equal(1L, await PendingMaintenanceAsync(share));
        Assert.Equal(0, await share.RunDueActionsAsync());
    }

    [Fact]
    [Trait("Case", "MF1-07")]
    public async Task A_new_share_has_a_journal_and_a_journal_behind_the_catalog_is_marked_stale_and_rebuilt()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);

        // The migration leaves the journal stale, and the first start fills it under its first generation.
        var fresh = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.NotEqual(Guid.Empty, fresh.Generation);
        Assert.Equal(fresh.Sequence, fresh.FloorSequence);
        Assert.Equal(1L, await PendingMaintenanceAsync(share));

        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Signal study" }),
            M2Scenario.Create("b", "video", new { title = "Harbor at dawn" }));
        var (a, b) = (ids["a"], ids["b"]);
        await world.Admin.AddVersionAsync(a, HashScenario.Hash(501));
        await world.Admin.AddVersionAsync(b, HashScenario.Hash(502));
        var filled = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.Equal(fresh.Generation, filled.Generation);

        // A restart of a current journal keeps the generation and the sequence.
        await share.RestartAsync();
        Assert.Equal(filled, await HashIndexScenario.AssertCurrentAsync(share));

        // An upgrade from a release without the journal: the migration's state, and rows only in the catalog.
        await M2Scenario.ExecuteAsync(share.Database, "DELETE FROM hash_index_items; UPDATE hash_index_state SET stale = true, stale_source = 'migration'");
        await share.RestartAsync();
        var upgraded = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.NotEqual(filled.Generation, upgraded.Generation);
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), (await HashIndexScenario.CurrentAsync(share)).Keys);

        // A statement outside the application removes a match. The commit step did not run, so the database marks the
        // journal stale and names the connection. Until the rebuild the journal still lists the hash.
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE hash_associations SET state = 'removed', ended_kind = 'removed', ended_at = now() WHERE hash = '{HashScenario.Hash(501)}'");
        var (stale, differences) = await share.HashIndexAsync();
        Assert.True(stale.Stale);
        Assert.NotEqual("metashare", stale.StaleSource);
        Assert.Equal([a], differences);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_index_pending"));

        // The server keeps writing while the journal is stale, and the daily maintenance rebuilds it.
        var admin = share.NewMember();
        await admin.SignInAsync(world.Admin.Username);
        await admin.AddVersionAsync(b, HashScenario.Hash(503));
        Assert.True((await HashIndexScenario.StateAsync(share)).Stale);
        share.Clock.Advance(TimeSpan.FromDays(1));
        await share.RunDueActionsAsync();
        var rebuilt = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.NotEqual(upgraded.Generation, rebuilt.Generation);
        Assert.Equal([b], (await HashIndexScenario.CurrentAsync(share)).Keys);

        // The same at a start: a stale journal is rebuilt before the server answers.
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE hash_associations SET state = 'removed', ended_kind = 'removed', ended_at = now() WHERE hash = '{HashScenario.Hash(502)}'");
        Assert.True((await HashIndexScenario.StateAsync(share)).Stale);
        await share.RestartAsync();
        var restarted = await HashIndexScenario.AssertCurrentAsync(share);
        Assert.NotEqual(rebuilt.Generation, restarted.Generation);
        Assert.Contains(HashScenario.Hash(503), await HashIndexScenario.ItemAsync(share, b));
        Assert.DoesNotContain(HashScenario.Hash(502), await HashIndexScenario.ItemAsync(share, b));
    }

    [Fact]
    [Trait("Case", "MF1-07")]
    public async Task An_external_change_during_a_rebuild_keeps_the_journal_stale()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Winter harbor" })))["v"];
        await world.Carla.AddVersionAsync(video, HashScenario.Hash(504));
        await M2Scenario.SetSettingAsync(share, "matches.minimum_confirmations", "1");
        Assert.True((await HashIndexScenario.StateAsync(share)).Stale);

        // The rebuild has read the catalog, but its new generation has not committed. Another connection still
        // sees the old stale flag and removes a match that the rebuild has already included.
        var generation = await RebuildWhileAsync(share, () => M2Scenario.ExecuteAsync(share.Database, """
            UPDATE hash_associations SET state = 'removed', ended_kind = 'removed', ended_at = now() WHERE state = 'live'
            """));
        var (state, differences) = await share.HashIndexAsync();
        await share.RestartAsync();
        Assert.Equal(generation, state.Generation);
        Assert.True(state.Stale);
        Assert.Equal([video], differences);
        Assert.NotEqual(generation, (await HashIndexScenario.AssertCurrentAsync(share)).Generation);
        Assert.Empty(await HashIndexScenario.CurrentAsync(share));
    }

    [Fact]
    [Trait("Case", "MF1-06")]
    public async Task Maintenance_keeps_the_generation_of_a_rebuild_that_commits_while_it_waits()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await M2World.CreateAsync(share);
        await M2Scenario.SetSettingAsync(share, "matches.minimum_confirmations", "1");
        Assert.True((await HashIndexScenario.StateAsync(share)).Stale);
        share.Clock.Advance(TimeSpan.FromDays(1));

        var generation = await RebuildWhileAsync(share, share.RunDueActionsAsync);
        Assert.Equal(generation, (await HashIndexScenario.AssertCurrentAsync(share)).Generation);
        Assert.Equal(1L, await PendingMaintenanceAsync(share));
        Assert.Equal(0, await share.RunDueActionsAsync());
    }

    // Let the competing operation finish or reach a lock held by the rebuild before committing the rebuild.
    // The ordering comes from PostgreSQL, independent of how fast either connection runs.
    private static Task<Guid> RebuildWhileAsync(TestShare share, Func<Task> competingOperation) =>
        share.QueryAsync(async db =>
        {
            var ct = TestContext.Current.CancellationToken;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await HashIndexJournal.LockAsync(db, ct);
            await HashIndexJournal.RebuildAsync(db, share.Clock, ct);
            var rebuilt = await HashIndexJournal.StateAsync(db, ct);
            var other = competingOperation();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            const string waiting = "SELECT EXISTS (SELECT FROM pg_locks WHERE NOT granted AND pg_backend_pid() = ANY(pg_blocking_pids(pid)))";
            while (!other.IsCompleted && !(await db.QueryAsync(waiting, r => r.GetBoolean(0), timeout.Token)).Single())
            {
                await Task.Delay(10, timeout.Token);
            }
            await transaction.CommitAsync(ct);
            await other;
            return rebuilt.Generation;
        });

    [Fact]
    [Trait("Case", "MF1-07")]
    [Trait("Case", "MF2-03")]
    public async Task A_backup_leaves_the_journal_out_and_a_restore_fills_it_under_a_new_generation()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Signal study" }),
            M2Scenario.Create("b", "video", new { title = "Harbor at dawn" }));
        await world.Admin.AddVersionAsync(ids["a"], HashScenario.Hash(601));
        var removed = await world.Admin.AddVersionAsync(ids["b"], HashScenario.Hash(602));
        await world.Admin.AddVersionAsync(ids["b"], HashScenario.Hash(603));
        await world.Admin.RemoveVersionDirectlyAsync(ids["b"], removed, expectArchival: false);
        var source = await HashIndexScenario.AssertCurrentAsync(share);
        var index = await HashIndexScenario.CurrentAsync(share);

        var key = await world.Admin.CreateApiKeyAsync("Library");
        using var library = share.NewApiClient(key.Secret);
        var page = await IndexApi.PageAsync(library, 1);
        Assert.NotNull(page.NextCursor);
        var before = await IndexApi.ReadAsync(library);
        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);
        var manifest = BackupScenario.ReadManifest(path);
        Assert.DoesNotContain(manifest.Tables, t => t.Table.StartsWith("hash_index_", StringComparison.Ordinal));
        Assert.Equal(["hash_index_items", "hash_index_pending", "hash_index_state"],
            manifest.ExcludedTables.Select(t => t.Table).Where(t => t.StartsWith("hash_index_", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        var target = await postgres.CreateDatabaseAsync();
        var restored = await BackupScenario.RestoreAsync(target, path, share.Clock, "--keep-api-keys");
        Assert.Contains("rebuild_hash_index", restored.ToJsonString());

        // The restored share reads the same index under another generation, without history.
        await using var copy = await TestShare.StartAsync(postgres, new TestShareOptions { Database = target });
        var state = await HashIndexScenario.AssertCurrentAsync(copy);
        Assert.NotEqual(source.Generation, state.Generation);
        Assert.Equal(state.Sequence, state.FloorSequence);
        Assert.Equal(index, await HashIndexScenario.CurrentAsync(copy));
        Assert.Equal(0L, await HashIndexScenario.RowsAsync(copy, "to_seq IS NOT NULL"));

        // The restored key ring and retained Administrator key still work. Only the index generation changed.
        using var resumed = copy.NewApiClient(key.Secret);
        await IndexApi.GoneAsync(resumed, page.NextCursor, before.Checkpoint);
        var after = await IndexApi.ReadAsync(resumed);
        Assert.Equal(before.Items.Keys, after.Items.Keys);
        foreach (var (id, versions) in before.Items)
        {
            Assert.Equal(versions, after.Items[id]);
        }
    }
}
