using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// MF1-03 and MF1-04, the hard cases of the hash index journal on the journal alone (decision record 0049): moves,
/// deletions and coalesced change sets, sequence numbers in commit order, and many competing writers under a reader
/// that pages through pinned snapshots and change sets.
/// </summary>
public sealed class MF1JournalHistoryTests(PostgresFixture postgres)
{
    private const string Merges = "/api/web/review/merges";

    /// <summary>Fails when any sequence in the range shows one hash on two videos; the snapshot read checks it.</summary>
    private static async Task AssertEverySequenceIsConsistentAsync(TestShare share, long from, long to)
    {
        for (var sequence = from; sequence <= to; sequence++)
        {
            await HashIndexScenario.SnapshotAsync(share, sequence);
        }
    }

    [Fact]
    [Trait("Case", "MF1-03")]
    public async Task A_change_set_holds_each_video_once_as_a_replacement_or_a_deletion()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Granite quarry" }),
            M2Scenario.Create("b", "video", new { title = "Granite quarry, night" }),
            M2Scenario.Create("c", "video", new { title = "Salt works" }),
            M2Scenario.Create("d", "video", new { title = "Salt works, restored" }),
            M2Scenario.Create("e", "video", new { title = "Lowland signal" }));
        var (a, b, c, d, e) = (ids["a"], ids["b"], ids["c"], ids["d"], ids["e"]);
        var hash = Enumerable.Range(0, 8).Select(i => HashScenario.Hash(100 + i)).ToArray();
        var moved = await world.Admin.AddVersionAsync(a, hash[0]);
        var stays = await world.Admin.AddVersionAsync(a, hash[1]);
        var only = await world.Admin.AddVersionAsync(c, hash[2]);
        await world.Admin.AddVersionAsync(d, hash[3]);
        var probable = await world.Carla.AddVersionAsync(e, hash[4]);
        var origin = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        var first = await HashIndexScenario.SnapshotAsync(share, origin);
        Assert.Equal(new[] { a, c, d, e }.Order(StringComparer.Ordinal), first.Keys);

        // A hash moves from video A to video B in one transaction: both change under one sequence number.
        await world.Cleo.ReportAsync(a, moved, "This file is the night cut.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash[0]),
            new { decision = "reassign", reason = "Belongs to the other film.", expectArchival = false, targetVideoId = b });
        var afterMove = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        Assert.Equal(origin + 1, afterMove);
        var move = await HashIndexScenario.ChangesAsync(share, origin, afterMove);
        Assert.Equal(new[] { a, b }.Order(StringComparer.Ordinal), move.Keys);
        Assert.Equal($"{stays}={hash[1]}:exact", move[a]);
        Assert.EndsWith($"={hash[0]}:exact", move[b]);

        // A video loses its last version and is archived: a deletion.
        await world.Admin.RemoveVersionDirectlyAsync(c, only, expectArchival: true);
        var afterLoss = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        Assert.Equal(new KeyValuePair<string, string?>[] { new(c, null) }, await HashIndexScenario.ChangesAsync(share, afterMove, afterLoss));

        // A merge retires the loser as a deletion and replaces the survivor's item with both versions.
        var preview = await world.Admin.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId = a, retiredId = d });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await world.Admin.SendAsync(HttpMethod.Post, Merges,
            new { survivorId = a, retiredId = d, reason = "Both records describe the same work.", previewToken = preview["previewToken"]!.GetValue<string>() }));
        var afterMerge = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        var merge = await HashIndexScenario.ChangesAsync(share, afterLoss, afterMerge);
        Assert.Equal(new[] { a, d }.Order(StringComparer.Ordinal), merge.Keys);
        Assert.Null(merge[d]);
        Assert.Contains(hash[1], merge[a]);
        Assert.Contains(hash[3], merge[a]);

        // A reactivated video returns with its version.
        await world.Admin.ReactivateAsync(c, versions: new[] { new { oshash = hash[2] } });
        var afterReturn = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        var returned = await HashIndexScenario.ChangesAsync(share, afterMerge, afterReturn);
        Assert.Equal([c], returned.Keys);
        Assert.EndsWith($"={hash[2]}:exact", returned[c]);

        // A probable version becomes exact: a replacement with the new confidence.
        Assert.Equal($"{probable}={hash[4]}:probable", first[e]);
        await world.Cleo.ConfirmAsync(e, probable);
        var afterConfirmation = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        Assert.Equal(new KeyValuePair<string, string?>[] { new(e, $"{probable}={hash[4]}:exact") }, await HashIndexScenario.ChangesAsync(share, afterReturn, afterConfirmation));

        // A change set over the whole range holds each video once with its latest item, and a client that applies it
        // to the first snapshot has the current index.
        var whole = await HashIndexScenario.ChangesAsync(share, origin, afterConfirmation);
        Assert.Equal(new[] { a, b, c, d, e }.Order(StringComparer.Ordinal), whole.Keys);
        Assert.Null(whole[d]);
        HashIndexScenario.Apply(first, whole);
        Assert.Equal(await HashIndexScenario.SnapshotAsync(share, afterConfirmation), first);

        // A video that changed and changed back is left out.
        var extra = await world.Admin.AddVersionAsync(b, hash[5]);
        await world.Admin.RemoveVersionDirectlyAsync(b, extra, expectArchival: false);
        var afterRoundTrip = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        Assert.Equal(afterConfirmation + 2, afterRoundTrip);
        Assert.Empty(await HashIndexScenario.ChangesAsync(share, afterConfirmation, afterRoundTrip));
        Assert.Equal([b], (await HashIndexScenario.ChangesAsync(share, afterConfirmation, afterConfirmation + 1)).Keys);

        // An earlier snapshot still reads as it did, and no sequence ever showed one hash on two videos.
        Assert.Equal(new[] { a, c, d, e }.Order(StringComparer.Ordinal), (await HashIndexScenario.SnapshotAsync(share, origin)).Keys);
        await AssertEverySequenceIsConsistentAsync(share, origin, afterRoundTrip);
    }

    [Fact]
    [Trait("Case", "MF1-03")]
    public async Task A_match_omitted_from_a_page_while_archived_returns_even_if_its_item_is_unchanged()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videos = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Dawn crossing" }),
            M2Scenario.Create("b", "video", new { title = "Noon crossing" }),
            M2Scenario.Create("c", "video", new { title = "Evening crossing" }));
        var ids = videos.Values.Order(StringComparer.Ordinal).ToArray();
        for (var i = 0; i < ids.Length; i++)
        {
            await world.Admin.AddVersionAsync(ids[i], HashScenario.Hash(120 + i));
        }

        var start = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        var copy = await HashIndexScenario.SnapshotAsync(share, start, pageSize: 1);
        // Model the live visibility check on the second page of the pinned snapshot.
        await world.Admin.ArchiveAsync(ids[1]);
        Assert.Empty(await HashIndexScenario.VisibleItemsAsync(share, ids[1]));
        Assert.True(copy.Remove(ids[1]));

        // The second video returns with its original version before the next sync. The third leaves for good.
        await world.Admin.ReactivateAsync(ids[1]);
        await world.Admin.ArchiveAsync(ids[2]);
        var end = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        var ordinary = await HashIndexScenario.ChangesAsync(share, start, end);
        Assert.Equal([ids[2]], ordinary.Keys);
        var changes = await HashIndexScenario.ChangesAsync(share, start, end, pageSize: 1, fromFilteredCheckpoint: true);
        Assert.Equal([ids[1], ids[2]], changes.Keys);
        Assert.Null(changes[ids[2]]);
        HashIndexScenario.Apply(copy, changes);
        Assert.Equal(await HashIndexScenario.CurrentAsync(share), copy);
    }

    [Fact]
    [Trait("Case", "MF1-04")]
    public async Task Writers_that_commit_in_the_opposite_order_of_their_start_never_hide_a_change_from_a_reader()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "First to start" }),
            M2Scenario.Create("b", "video", new { title = "First to commit" }));
        var (a, b) = (ids["a"], ids["b"]);
        var origin = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;

        var slowWrote = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The slow writer starts first and writes first, and commits only after the fast writer has committed.
        var slow = HashIndexScenario.WriteAsync(share, async db =>
        {
            await HashIndexScenario.AddAsync(db, a, "slow", HashScenario.Hash(201));
            slowWrote.SetResult();
            await fastCommitted.Task;
        });
        await slowWrote.Task;
        await HashIndexScenario.WriteAsync(share, db => HashIndexScenario.AddAsync(db, b, "fast", HashScenario.Hash(202)));
        var seen = await HashIndexScenario.StateAsync(share);
        Assert.Equal(origin + 1, seen.Sequence);
        Assert.Equal([b], (await HashIndexScenario.ChangesAsync(share, origin, seen.Sequence)).Keys);
        fastCommitted.SetResult();
        await slow;

        // The reader's checkpoint is the fast writer's sequence. The slow writer's change lies after it.
        var end = (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;
        Assert.Equal(origin + 2, end);
        Assert.Equal([a], (await HashIndexScenario.ChangesAsync(share, seen.Sequence, end)).Keys);
        Assert.Equal([b], (await HashIndexScenario.SnapshotAsync(share, seen.Sequence)).Keys);
    }

    [Fact]
    [Trait("Case", "MF1-04")]
    public async Task A_thousand_competing_writers_and_a_paging_reader_never_miss_or_duplicate_a_video()
    {
        const int Writers = 1000;
        const int Videos = 40;
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videos = new List<string>();
        for (var batch = 0; batch < Videos / 10; batch++)
        {
            var created = await world.Admin.PublishDirectlyAsync(
                [.. Enumerable.Range(0, 10).Select(i => M2Scenario.Create($"v{i}", "video", new { title = $"Reel {batch * 10 + i:00}" }, explanation: "Each reel is a separate film."))]);
            videos.AddRange(created.Values);
        }
        var origin = await HashIndexScenario.AssertCurrentAsync(share);

        // Writer n adds a version to one video. Every fourth then removes it, every fourth moves it to another video in
        // one transaction, and every tenth starts with a transaction that is rolled back.
        string Home(int n) => videos[n % Videos];
        string Away(int n) => videos[(n + 7) % Videos];
        async Task WriterAsync(int n)
        {
            var (version, hash) = ($"w{n:0000}", HashScenario.Hash(10_000 + n));
            if (n % 10 == 9)
            {
                await HashIndexScenario.WriteAsync(share, db => HashIndexScenario.AddAsync(db, Home(n), $"x{n:0000}", HashScenario.Hash(20_000 + n)), commit: false);
            }
            await HashIndexScenario.WriteAsync(share, db => HashIndexScenario.AddAsync(db, Home(n), version, hash));
            if (n % 4 == 2)
            {
                await HashIndexScenario.WriteAsync(share, db => HashIndexScenario.RemoveAsync(db, Home(n), version));
            }
            else if (n % 4 == 3)
            {
                await HashIndexScenario.WriteAsync(share, async db =>
                {
                    await HashIndexScenario.RemoveAsync(db, Home(n), version);
                    await HashIndexScenario.AddAsync(db, Away(n), $"m{n:0000}", hash);
                });
            }
        }

        // The reader keeps a copy like a library: a first snapshot, then change sets from checkpoint to checkpoint. At
        // every checkpoint its copy must equal a fresh snapshot of that sequence, and the snapshot it read before must
        // still read the same.
        var done = false;
        var checkpoints = 0;
        async Task ReaderAsync()
        {
            var sequence = origin.Sequence;
            var model = await HashIndexScenario.SnapshotAsync(share, sequence, pageSize: 7);
            while (true)
            {
                var last = Volatile.Read(ref done);
                var state = await HashIndexScenario.StateAsync(share);
                Assert.Equal(origin.Generation, state.Generation);
                if (state.Sequence > sequence)
                {
                    var pinned = await HashIndexScenario.SnapshotAsync(share, state.Sequence, pageSize: 7);
                    HashIndexScenario.Apply(model, await HashIndexScenario.ChangesAsync(share, sequence, state.Sequence, pageSize: 7));
                    Assert.Equal(pinned, model);
                    Assert.Equal(pinned, await HashIndexScenario.SnapshotAsync(share, state.Sequence, pageSize: 11));
                    sequence = state.Sequence;
                    checkpoints++;
                }
                if (last)
                {
                    return;
                }
            }
        }

        var reader = Task.Run(ReaderAsync, TestContext.Current.CancellationToken);
        await Parallel.ForEachAsync(Enumerable.Range(0, Writers), new ParallelOptions { MaxDegreeOfParallelism = 24, CancellationToken = TestContext.Current.CancellationToken },
            async (n, _) => await WriterAsync(n));
        Volatile.Write(ref done, true);
        await reader;
        Assert.True(checkpoints > 5, $"The reader took only {checkpoints} checkpoints.");

        // The final index is exactly what the writers' plan leaves, and it equals the shared query.
        var expected = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        for (var n = 0; n < Writers; n++)
        {
            var hash = HashScenario.Hash(10_000 + n);
            var (video, version) = (n % 4) switch
            {
                2 => (null, null),
                3 => (Away(n), $"m{n:0000}"),
                _ => (Home(n), $"w{n:0000}"),
            };
            if (video is not null)
            {
                (expected.TryGetValue(video, out var set) ? set : expected[video] = new SortedSet<string>(StringComparer.Ordinal)).Add($"{version}={hash}:exact");
            }
        }
        var end = await HashIndexScenario.AssertCurrentAsync(share);
        var index = await HashIndexScenario.SnapshotAsync(share, end.Sequence, pageSize: 7);
        Assert.Equal(expected.ToDictionary(e => e.Key, e => string.Join(",", e.Value)), index);
        // One sequence number per committed transaction that changed an item: an add each, and a second step for half.
        Assert.Equal(origin.Sequence + Writers + Writers / 2, end.Sequence);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_index_pending"));
    }
}
