using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// MF1-02: every writer that changes which versions are visible leaves the hash index journal equal to the shared
/// visibility query (decision record 0049). Each test drives one group of writers through the real web API and the
/// Contribution API and compares after every action. A writer that changes nothing visible writes no row, and a
/// rolled-back writer leaves nothing. <see cref="TestShare.DisposeAsync"/> repeats the comparison for every other
/// integration test, which covers the operations of the permission sweep.
/// </summary>
public sealed class MF1JournalWriterTests(PostgresFixture postgres)
{
    private const string Merges = "/api/web/review/merges";

    private static async Task<long> CurrentAsync(TestShare share) => (await HashIndexScenario.AssertCurrentAsync(share)).Sequence;

    private static string Item(params (string Version, string Hash, string Confidence)[] versions) =>
        string.Join(",", versions.OrderBy(v => v.Version, StringComparer.Ordinal).Select(v => $"{v.Version}={v.Hash}:{v.Confidence}"));

    [Fact]
    [Trait("Case", "MF1-02")]
    public async Task Standalone_versions_and_published_proposals_write_the_item_and_unrelated_changes_write_nothing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var start = await CurrentAsync(share);
        Assert.Empty(await HashIndexScenario.CurrentAsync(share));

        // A video without a version has no item, and publishing it writes nothing.
        var a = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Signal study" })))["a"];
        Assert.Equal(start, await CurrentAsync(share));

        // A standalone version.
        var first = await world.Carla.AddVersionAsync(a, HashScenario.Hash(1));
        Assert.Equal(start + 1, await CurrentAsync(share));
        Assert.Equal(Item((first, HashScenario.Hash(1), "exact")), await HashIndexScenario.ItemAsync(share, a));

        // A direct publication adds one version and removes another in one transaction: one sequence number.
        await world.Admin.PublishDirectlyAsync(new
        {
            @ref = a,
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new JsonObject { ["title"] = "Signal study" },
            versions = new[] { new { oshash = HashScenario.Hash(2) } },
            removedVersions = new[] { first },
        });
        Assert.Equal(start + 2, await CurrentAsync(share));
        var item = await HashIndexScenario.ItemAsync(share, a);
        Assert.EndsWith($"={HashScenario.Hash(2)}:exact", item);
        Assert.DoesNotContain(HashScenario.Hash(1), item);

        // An approved submission creates a video with a version: the item appears with the approval, not with the submission.
        var submission = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Create("b", "video", new { title = "Harbor at dawn" }, versions: new[] { new { oshash = HashScenario.Hash(3) } }));
        Assert.Equal(start + 2, await CurrentAsync(share));
        var b = (await world.Admin.ApproveAsync(submission, 1)).RecordIds!["b"];
        Assert.Equal(start + 3, await CurrentAsync(share));
        Assert.EndsWith($"={HashScenario.Hash(3)}:exact", await HashIndexScenario.ItemAsync(share, b));

        // Changes that leave the item as it was write no row: a new title, a confirmation that flips nothing, a lookup.
        var rows = await HashIndexScenario.RowsAsync(share);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(b, "video", 1, new { title = "Harbor at first light" }));
        var bVersion = (await world.Reader.VisibleVersionsAsync(b))!.Single().Id;
        await world.Cleo.ConfirmAsync(b, bVersion);
        var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        Assert.True(await HashScenario.ResolvesAsync(api, HashScenario.Hash(3)));
        Assert.False(await HashScenario.ResolvesAsync(api, HashScenario.Hash(99)));
        Assert.Equal(start + 3, await CurrentAsync(share));
        Assert.Equal(rows, await HashIndexScenario.RowsAsync(share));

        // A refused addition and a rolled-back transaction leave no row and no pending note.
        var (status, _, _) = await world.Cleo.AddVersionAsync(a, new { oshash = HashScenario.Hash(3) });
        Assert.NotEqual(HttpStatusCode.Created, status);
        await HashIndexScenario.WriteAsync(share, db => HashIndexScenario.AddAsync(db, a, "rolled-back", HashScenario.Hash(4)), commit: false);
        Assert.Equal(start + 3, await CurrentAsync(share));
        Assert.Equal(rows, await HashIndexScenario.RowsAsync(share));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_index_pending"));
    }

    [Fact]
    [Trait("Case", "MF1-02")]
    public async Task Report_decisions_blocks_and_transfers_of_reserved_hashes_keep_the_journal_current()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Granite quarry" }),
            M2Scenario.Create("b", "video", new { title = "Granite quarry, night" }),
            M2Scenario.Create("c", "video", new { title = "Salt works" }));
        var (a, b, c) = (ids["a"], ids["b"], ids["c"]);
        var hash = Enumerable.Range(0, 6).Select(i => HashScenario.Hash(20 + i)).ToArray();
        var versions = new List<string>();
        foreach (var value in hash[..4])
        {
            versions.Add(await world.Carla.AddVersionAsync(a, value));
            await world.Cleo.ReportAsync(a, versions[^1], "This file belongs elsewhere.");
        }
        var cVersion = await world.Carla.AddVersionAsync(c, hash[4]);
        var sequence = await CurrentAsync(share);

        // Dismissed: the match stays and nothing is written.
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash[0]), new { decision = "dismiss", reason = "The match is correct." });
        Assert.Equal(sequence, await CurrentAsync(share));

        // Removed: the version leaves the item.
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash[1]), new { decision = "remove", reason = "Wrong film.", expectArchival = false });
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.DoesNotContain(hash[1], await HashIndexScenario.ItemAsync(share, a));

        // Reassigned: both videos change under one sequence number.
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash[2]),
            new { decision = "reassign", reason = "Belongs to the other film.", expectArchival = false, targetVideoId = b, label = "Moved" });
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.DoesNotContain(hash[2], await HashIndexScenario.ItemAsync(share, a));
        Assert.Contains(hash[2], await HashIndexScenario.ItemAsync(share, b));

        // Blocked: the hash leaves the index, and lifting the block does not bring the removed version back.
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash[3]), new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.DoesNotContain(hash[3], await HashIndexScenario.ItemAsync(share, a));
        var blockId = (await world.Admin.GetAsync<JsonObject>("/api/web/review/hash-blocks"))["items"]!.AsArray().Single()!["id"]!.GetValue<long>();
        await world.Admin.PostAsync<JsonObject>($"/api/web/review/hash-blocks/{blockId}/lift", new { reason = "The collision was resolved." });
        await CurrentAsync(share);
        Assert.Empty(await HashIndexScenario.VisibleHashesAsync(share, hash[3]));

        // The hash of an archived video is reserved and hidden. A transfer moves it to a published video.
        var reserved = await HashScenario.LiveAssociationAsync(share, hash[4]);
        await world.Admin.ArchiveAsync(c);
        sequence = await CurrentAsync(share);
        Assert.Null(await HashIndexScenario.ItemAsync(share, c));
        await world.Admin.TransferReservedAsync(reserved, b);
        Assert.Equal(sequence + 1, await CurrentAsync(share));
        Assert.Contains(hash[4], await HashIndexScenario.ItemAsync(share, b));
        Assert.NotNull(cVersion);
    }

    [Fact]
    [Trait("Case", "MF1-02")]
    public async Task Cleanup_after_misuse_merges_archival_reactivation_and_retention_keep_the_journal_current()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var sam = await share.AddMemberAsync(world.Admin, "contributor", "sam");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Tide tables" }),
            M2Scenario.Create("b", "video", new { title = "Tide tables, restored" }),
            M2Scenario.Create("c", "video", new { title = "Lowland signal" }),
            M2Scenario.Create("d", "video", new { title = "Fading signal" }));
        var (a, b, c, d) = (ids["a"], ids["b"], ids["c"], ids["d"]);
        var hash = Enumerable.Range(0, 6).Select(i => HashScenario.Hash(40 + i)).ToArray();
        await world.Carla.AddVersionAsync(a, hash[0]);
        var misused = await sam.AddVersionAsync(a, hash[1]);
        await world.Carla.AddVersionAsync(b, hash[2]);
        await world.Carla.AddVersionAsync(c, hash[3]);
        await world.Carla.AddVersionAsync(d, hash[4]);
        var sequence = await CurrentAsync(share);

        // Cleanup after misuse removes the member's match.
        var association = await HashScenario.LiveAssociationAsync(share, hash[1]);
        await mona.PostAsync<JsonObject>("/api/web/review/members/sam/hash-contributions/remove",
            new { associationIds = new[] { association }, reason = "Matches supplied in bulk without checking.", expectedArchivedVideoIds = Array.Empty<string>() });
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.DoesNotContain(hash[1], await HashIndexScenario.ItemAsync(share, a));
        Assert.NotNull(misused);

        // A merge retires one video and moves its version to the survivor.
        var preview = await mona.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId = a, retiredId = b });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await mona.SendAsync(HttpMethod.Post, Merges,
            new { survivorId = a, retiredId = b, reason = "Both records describe the same work.", previewToken = preview["previewToken"]!.GetValue<string>() }));
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Null(await HashIndexScenario.ItemAsync(share, b));
        var merged = await HashIndexScenario.ItemAsync(share, a);
        Assert.Contains(hash[0], merged);
        Assert.Contains(hash[2], merged);

        // Archival removes the item, and reactivation brings it back with its version.
        var before = await HashIndexScenario.ItemAsync(share, c);
        await mona.ArchiveAsync(c);
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Null(await HashIndexScenario.ItemAsync(share, c));
        await mona.ReactivateAsync(c);
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Equal(before, await HashIndexScenario.ItemAsync(share, c));

        // The last version is removed: the video is archived and leaves the index.
        var dVersion = (await world.Reader.VisibleVersionsAsync(d))!.Single().Id;
        await mona.RemoveVersionDirectlyAsync(d, dVersion, expectArchival: true);
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Null(await HashIndexScenario.ItemAsync(share, d));

        // Archive retention deletes an archived video for good. Its hash was already out of the index.
        await world.Admin.SetRetentionDaysAsync(30);
        await mona.ArchiveAsync(c);
        Assert.Equal(++sequence, await CurrentAsync(share));
        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, mona);
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, c));
        await CurrentAsync(share);
        Assert.Equal([a], (await HashIndexScenario.CurrentAsync(share)).Keys);
    }

    [Fact]
    [Trait("Case", "MF1-02")]
    public async Task Content_restrictions_set_and_lifted_keep_the_journal_current()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Spam harbor" }),
            M2Scenario.Create("b", "video", new { title = "Quillwort harbor", description = "A quiet harbor film." }));
        var (a, b) = (ids["a"], ids["b"]);
        await world.Carla.AddVersionAsync(a, HashScenario.Hash(60));
        await world.Carla.AddVersionAsync(b, HashScenario.Hash(61));
        var sequence = await CurrentAsync(share);
        var (itemA, itemB) = (await HashIndexScenario.ItemAsync(share, a), await HashIndexScenario.ItemAsync(share, b));

        // A hidden record leaves the index and returns when the decision is reversed.
        var hidden = await mona.DecideAsync((await world.Reader.ReportRecordAsync(a)).Str("subjectKey"), "hide", "The record is spam.");
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Null(await HashIndexScenario.ItemAsync(share, a));
        await mona.ReverseAsync(hidden);
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Equal(itemA, await HashIndexScenario.ItemAsync(share, a));

        // A hidden field other than the primary title leaves the video visible and writes nothing.
        await mona.DecideAsync((await world.Reader.ReportFieldAsync(b, "description")).Str("subjectKey"), "hide", "Insults a private person.");
        Assert.Equal(sequence, await CurrentAsync(share));
        Assert.Equal(itemB, await HashIndexScenario.ItemAsync(share, b));

        // A hidden primary title withholds the video. A new title makes it visible again.
        await mona.DecideAsync((await world.Reader.ReportFieldAsync(b, "title")).Str("subjectKey"), "hide", "The title is a slur.");
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Null(await HashIndexScenario.ItemAsync(share, b));
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(b, "video", 1, new { title = "Calm harbor" }));
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Equal(itemB, await HashIndexScenario.ItemAsync(share, b));
    }

    [Fact]
    [Trait("Case", "MF1-02")]
    public async Task Confirmations_and_observations_write_a_row_only_when_they_flip_the_confidence()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var dana = await share.AddMemberAsync(world.Admin, "reader", "dana");
        await world.Admin.SetMinimumConfirmationsAsync(2);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" })))["v"];
        var hash = HashScenario.Hash(70);
        var version = await world.Carla.AddVersionAsync(video, hash);
        var sequence = await CurrentAsync(share);
        Assert.Equal(Item((version, hash, "probable")), await HashIndexScenario.ItemAsync(share, video));

        // The first confirmation changes nothing a library reads.
        await world.Cleo.ConfirmAsync(video, version);
        Assert.Equal(sequence, await CurrentAsync(share));

        // An automatic observation through the Contribution API reaches the threshold: the item turns exact once.
        using var source = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Source", "read", "confirm")).Secret);
        var observed = (await source.PostAsync("match-observations", new { items = new[] { new { videoId = video, versionId = version, oshash = hash } } }))
            .Expect(HttpStatusCode.OK).Json["items"]!.AsArray().Single()!.Str("status");
        Assert.Equal("counted", observed);
        Assert.Equal(++sequence, await CurrentAsync(share));
        Assert.Equal(Item((version, hash, "exact")), await HashIndexScenario.ItemAsync(share, video));

        // A third confirmation changes nothing again.
        await dana.ConfirmAsync(video, version);
        Assert.Equal(sequence, await CurrentAsync(share));
        Assert.Equal(1L, await HashIndexScenario.RowsAsync(share, "to_seq IS NOT NULL"));
    }
}
