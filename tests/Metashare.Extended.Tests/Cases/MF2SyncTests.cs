using System.Net;
using System.Net.Http.Json;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.HashIndex;
using static Metashare.Extended.Tests.Infrastructure.IndexApi;

namespace Metashare.Extended.Tests.Cases;

public sealed class MF2SyncTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "MF2-01")]
    public async Task Three_snapshot_pages_and_each_change_set_pin_their_own_cut_even_across_retries_and_key_rotation()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var original = await admin.CreateApiKeyAsync("Library");
        using var api = share.NewApiClient(original.Secret);
        var empty = await PageAsync(api);
        Assert.Equal("snapshot", empty.Mode);
        Assert.Empty(empty.Items);
        Assert.NotNull(empty.Checkpoint);

        await SeedAsync(share, 250);
        var first = await PageAsync(api);
        Assert.Equal(100, first.Items.Length);
        Assert.NotNull(first.NextCursor);
        // Add one version on each side of the cursor and new videos beyond the last page.
        await admin.AddVersionAsync(Video(1), HashScenario.Hash(1));
        await admin.AddVersionAsync(Video(220), HashScenario.Hash(2));
        await SeedAsync(share, 3, first: 251);

        var second = await PageAsync(api, cursor: first.NextCursor);
        Assert.Equal(100, second.Items.Length);
        Assert.NotNull(second.NextCursor);
        var replacement = await admin.CreateApiKeyAsync("Replacement");
        await admin.ExpectStatusAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{original.Key.Id}", null, HttpStatusCode.NoContent);
        using var denied = await api.PostAsJsonAsync("v1/sync", Request(100, first.NextCursor));
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await share.RestartAsync();
        using var rotated = share.NewApiClient(replacement.Secret);
        var replay = await PageAsync(rotated, cursor: first.NextCursor);
        Assert.Equal(second.Items.Select(i => i.Id), replay.Items.Select(i => i.Id));
        Assert.Equal(second.Items.SelectMany(i => i.Versions), replay.Items.SelectMany(i => i.Versions));
        var last = await PageAsync(rotated, cursor: second.NextCursor);
        Assert.Equal(50, last.Items.Length);
        Assert.NotNull(last.Checkpoint);
        Assert.Equal(("snapshot", "snapshot", "snapshot"), (first.Mode, second.Mode, last.Mode));
        var snapshot = first.Items.Concat(second.Items).Concat(last.Items).ToArray();
        Assert.Equal(Enumerable.Range(1, 250).Select(Video), snapshot.Select(i => i.Id));
        Assert.All(snapshot, item => Assert.Single(item.Versions));
        Assert.Equal(last.Items.Select(i => i.Id), (await PageAsync(rotated, cursor: replay.NextCursor)).Items.Select(i => i.Id));

        var changes = await PageAsync(rotated, 2, last.Checkpoint);
        Assert.Equal("changes", changes.Mode);
        Assert.Equal([Video(1), Video(220)], changes.Items.Select(i => i.Id));
        Assert.All(changes.Items, item => Assert.Equal(2, item.Versions.Length));
        Assert.NotNull(changes.NextCursor);
        using var signer = share.NewMember();
        await signer.SignInAsync(ShareScenario.AdministratorName);
        var reader = await share.AddMemberAsync(signer, "reader", "rhea");
        using var another = share.NewApiClient((await reader.CreateApiKeyAsync("Other library")).Secret);
        await signer.AddVersionAsync(Video(253), HashScenario.Hash(3));
        await signer.AddVersionAsync(Video(253), HashScenario.Hash(4));
        await signer.ArchiveAsync(Video(2));
        var more = await PageAsync(another, 1, changes.NextCursor);
        Assert.Equal([Video(251)], more.Items.Select(i => i.Id));
        Assert.NotNull(more.NextCursor);
        var final = await PageAsync(another, 2, more.NextCursor);
        Assert.Equal([Video(252), Video(253)], final.Items.Select(i => i.Id));
        Assert.All(final.Items, item => Assert.Single(item.Versions));
        Assert.NotNull(final.Checkpoint);

        var delta = await ReadAsync(rotated, final.Checkpoint, limit: 1);
        Assert.Equal(2, delta.Pages);
        Assert.Equal([Video(2), Video(253)], delta.Items.Keys.Order(StringComparer.Ordinal));
        Assert.Null(delta.Items[Video(2)]);
        Assert.Equal(3, delta.Items[Video(253)]!.Length);
        var unchanged = await PageAsync(rotated, cursor: delta.Checkpoint);
        Assert.Equal("changes", unchanged.Mode);
        Assert.Empty(unchanged.Items);
        Assert.Empty(unchanged.Deleted);
        Assert.NotNull(unchanged.Checkpoint);

        var model = snapshot.ToDictionary(i => i.Id, i => i.Versions, StringComparer.Ordinal);
        foreach (var item in changes.Items.Concat(more.Items).Concat(final.Items))
        {
            model[item.Id] = item.Versions;
        }
        model.Remove(Video(2));
        model[Video(253)] = delta.Items[Video(253)]!;
        var current = await ReadAsync(rotated);
        Assert.Equal(current.Items.Keys.Order(StringComparer.Ordinal), model.Keys.Order(StringComparer.Ordinal));
        foreach (var (id, versions) in model)
        {
            Assert.Equal(versions, current.Items[id]);
        }
    }

    [Fact]
    [Trait("Case", "MF2-02")]
    public async Task A_reassignment_across_the_snapshot_cursor_replaces_both_videos_in_one_paged_change_set()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var client = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 2);
        var moved = HashScenario.Hash(25);
        var version = await world.Carla.AddVersionAsync(Video(2), moved);
        var first = await PageAsync(client, 1);
        Assert.Equal(Video(1), Assert.Single(first.Items).Id);
        Assert.NotNull(first.NextCursor);

        // The destination is behind the cursor. The source is still ahead of it.
        await world.Cleo.ReportAsync(Video(2), version, "The file belongs to the first study.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, moved),
            new { decision = "reassign", reason = "Confirmed the location.", expectArchival = false, targetVideoId = Video(1) });
        var last = await PageAsync(client, 1, first.NextCursor);
        Assert.Equal(Video(2), Assert.Single(last.Items).Id);
        Assert.NotNull(last.Checkpoint);
        Assert.DoesNotContain(first.Items.Concat(last.Items).SelectMany(i => i.Versions), v => v.Hashes.Oshash == moved);

        var delta = await ReadAsync(client, last.Checkpoint, limit: 1);
        Assert.Equal(2, delta.Pages);
        Assert.Equal([Video(1), Video(2)], delta.Items.Keys);
        Assert.Single(delta.Items[Video(1)]!, v => v.Hashes.Oshash == moved);
        Assert.Equal(last.Items[0].Versions, delta.Items[Video(2)]);
        var fresh = await ReadAsync(client);
        foreach (var (id, current) in fresh.Items)
        {
            Assert.Equal(current, delta.Items[id]);
        }
        Assert.Empty((await ReadAsync(client, delta.Checkpoint)).Items);
    }

    [Fact]
    [Trait("Case", "MF2-02")]
    public async Task Snapshots_skip_hidden_pages_and_recover_unchanged_items_even_after_another_filtered_change_set()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        using var client = share.NewApiClient((await admin.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 6);
        var first = await PageAsync(client, 1);
        Assert.Equal(Video(1), Assert.Single(first.Items).Id);
        await admin.ArchiveAsync(Video(2));
        await admin.ArchiveAsync(Video(3));
        var fourth = await PageAsync(client, 1, first.NextCursor);
        Assert.Equal(Video(4), Assert.Single(fourth.Items).Id);
        Assert.NotNull(fourth.NextCursor);
        await admin.ReactivateAsync(Video(2));
        var end = await PageAsync(client, 2, fourth.NextCursor);
        Assert.Equal([Video(5), Video(6)], end.Items.Select(i => i.Id));
        Assert.NotNull(end.Checkpoint);
        await admin.ReactivateAsync(Video(3));
        await admin.AddVersionAsync(Video(5), HashScenario.Hash(10));
        await admin.AddVersionAsync(Video(6), HashScenario.Hash(11));

        // The previous checkpoint's flag must survive page one. Repeated changes to 2 and 3 cancelled out.
        var restored = await PageAsync(client, 1, end.Checkpoint);
        Assert.Equal(Video(2), Assert.Single(restored.Items).Id);
        await admin.ArchiveAsync(Video(5));
        var restoredAgain = await PageAsync(client, 1, restored.NextCursor);
        Assert.Equal(Video(3), Assert.Single(restoredAgain.Items).Id);
        var removed = await PageAsync(client, 1, restoredAgain.NextCursor);
        Assert.Empty(removed.Items);
        Assert.Equal([Video(5)], removed.Deleted);
        Assert.NotNull(removed.NextCursor);
        await admin.ReactivateAsync(Video(5));
        var final = await PageAsync(client, 1, removed.NextCursor);
        Assert.Equal(Video(6), Assert.Single(final.Items).Id);
        Assert.NotNull(final.Checkpoint);
        var recovery = await ReadAsync(client, final.Checkpoint, limit: 1);
        Assert.Equal([Video(5)], recovery.Items.Keys);
        Assert.Equal(2, recovery.Items[Video(5)]!.Length);
        // No page of the recovery was filtered. Subsequent round trips coalesce normally again.
        await admin.ArchiveAsync(Video(6));
        await admin.ReactivateAsync(Video(6));
        Assert.Empty((await ReadAsync(client, recovery.Checkpoint, limit: 1)).Items);
    }

    [Fact]
    [Trait("Case", "MF2-02")]
    public async Task A_new_block_removes_only_the_hidden_version_and_an_entirely_hidden_tail_finishes_the_snapshot()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var client = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 4);
        var hash = HashScenario.Hash(12);
        var version = await world.Carla.AddVersionAsync(Video(2), hash);
        var first = await PageAsync(client, 1);
        await world.Cleo.ReportAsync(Video(2), version, "Two films share this file hash.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash),
            new { decision = "block", reason = "Confirmed collision.", expectArchival = false });
        await world.Admin.ArchiveAsync(Video(3));
        await world.Admin.ArchiveAsync(Video(4));
        var second = await PageAsync(client, 1, first.NextCursor);
        Assert.Equal("f000000001", Assert.Single(Assert.Single(second.Items).Versions).Id);
        Assert.NotNull(second.NextCursor);
        var end = await PageAsync(client, 1, second.NextCursor);
        Assert.Empty(end.Items);
        Assert.NotNull(end.Checkpoint);
        var delta = await ReadAsync(client, end.Checkpoint, limit: 1);
        Assert.Equal(3, delta.Pages);
        Assert.Equal(second.Items[0].Versions, delta.Items[Video(2)]);
        Assert.Null(delta.Items[Video(3)]);
        Assert.Null(delta.Items[Video(4)]);
    }

    [Fact]
    [Trait("Case", "MF2-03")]
    public async Task An_invented_tampered_foreign_old_or_expired_cursor_requires_a_fresh_snapshot()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        using var client = share.NewApiClient((await admin.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 2, idLength: 200);
        var first = await PageAsync(client, 1);
        var cursor = first.NextCursor!;
        var checkpoint = (await PageAsync(client, 1, cursor)).Checkpoint!;
        await using var other = await TestShare.StartAsync(postgres);
        var owner = await other.CompleteSetupAsync();
        using var foreign = other.NewApiClient((await owner.CreateApiKeyAsync("Other share")).Secret);
        await GoneAsync(foreign, cursor, checkpoint);
        await GoneAsync(client, "expired-fixture-cursor", "?", new string('x', 1024), cursor + "=",
            cursor[..20] + (cursor[20] == 'A' ? 'B' : 'A') + cursor[21..]);
        await admin.SetMinimumConfirmationsAsync(1);
        await GoneAsync(client, cursor, checkpoint);
        var fresh = await PageAsync(client, 1);
        share.Clock.Advance(TimeSpan.FromDays(29));
        var aged = await PageAsync(client, 1, fresh.NextCursor);
        var renewed = await PageAsync(client, 1, aged.Checkpoint);
        share.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Empty((await ReadAsync(client, aged.Checkpoint)).Items);
        share.Clock.Advance(TimeSpan.FromTicks(1));
        // Even without any pruning, time counts from the first page of the run.
        await GoneAsync(client, fresh.NextCursor!, aged.Checkpoint!);
        Assert.Empty((await ReadAsync(client, renewed.Checkpoint)).Items);
    }

    [Fact]
    [Trait("Case", "MF2-03")]
    public async Task The_floor_applies_to_the_start_of_a_change_set_and_stale_reads_back_off_until_a_rebuild()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        using var client = share.NewApiClient((await admin.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 3);
        var start = await ReadAsync(client);
        await admin.AddVersionAsync(Video(1), HashScenario.Hash(40));
        var atFloor = await ReadAsync(client);
        await admin.AddVersionAsync(Video(2), HashScenario.Hash(41));
        var changes = await PageAsync(client, 1, start.Checkpoint);
        Assert.NotNull(changes.NextCursor);
        // Move only the journal clock forward so the tokens themselves are still young.
        var later = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(share.Clock.GetUtcNow() + TimeSpan.FromDays(31));
        await M2Scenario.ExecuteAsync(share.Database,
            "UPDATE hash_index_items SET closed_at = closed_at + interval '2 days' WHERE video_id = '" + Video(2) + "'");
        await HashIndexScenario.WriteAsync(share, db => new HashIndexJournal(db, later).PruneAsync(default));
        await GoneAsync(client, start.Checkpoint, changes.NextCursor);
        Assert.Equal([Video(2)], (await ReadAsync(client, atFloor.Checkpoint)).Items.Keys);

        await M2Scenario.ExecuteAsync(share.Database, "UPDATE video_versions SET state = 'removed' WHERE video_id = '" + Video(2) + "'");
        foreach (var response in new[]
        {
            await client.PostAsJsonAsync("v1/sync", Request(1, atFloor.Checkpoint)),
            await client.PostAsJsonAsync("v1/video", new { id = Video(2) }),
        })
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
            }
        }
        Assert.True(await share.QueryAsync(db => new HashIndexJournal(db, share.Clock).RebuildIfStaleAsync(default)));
        await GoneAsync(client, atFloor.Checkpoint);
        Assert.DoesNotContain(Video(2), (await ReadAsync(client)).Items.Keys);
    }
}
