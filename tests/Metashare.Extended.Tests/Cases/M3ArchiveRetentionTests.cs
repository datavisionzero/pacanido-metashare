using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Archive;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-11 with the fake clock and the real scheduled-action worker: zero keeps archived records without limit; a
/// positive value fixes a deletion deadline at archival; open reactivation and reassignment requests defer deletion
/// without moving it; expiry blocks new reactivations; deletion frees only still-reserved hashes, keeps blocks and
/// reassigned matches, and releases image references once; two workers and downtime past the deadline delete each
/// record exactly once; and an approved reactivation racing the deletion wins cleanly.
/// </summary>
public sealed class M3ArchiveRetentionTests(PostgresFixture postgres)
{
    private static async Task<(TestShare Share, RecordingArchivedRecordReferences Images)> StartAsync(PostgresFixture postgres)
    {
        var images = new RecordingArchivedRecordReferences();
        var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services => services.AddSingleton<IArchivedRecordReferences>(images),
        });
        return (share, images);
    }

    private static Task<string?> RetentionActionAsync(TestShare share, string recordId) => DatabaseSnapshot.ScalarAsync<string>(share.Database, $"""
        SELECT state || '|' || coalesce(outcome, '') FROM scheduled_actions WHERE kind = 'archive.retention_deletion' AND subject_id = '{recordId}' ORDER BY id DESC LIMIT 1
        """);

    private static Task<string?> RetainUntilAsync(TestShare share, string recordId) => DatabaseSnapshot.ScalarAsync<string>(share.Database,
        $"SELECT retain_until::text FROM record_archivals WHERE record_id = '{recordId}' ORDER BY archived_at DESC LIMIT 1");

    [Fact]
    [Trait("Case", "M3-11")]
    public async Task Zero_keeps_records_and_a_positive_value_deletes_once_at_the_deadline_freeing_only_reserved_hashes()
    {
        var (share, images) = await StartAsync(postgres);
        await using var _ = share;
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Lowland Films" }),
            M2Scenario.Create("k", "video", new { title = "Kept forever" }),
            M2Scenario.Create("v", "video", new { title = "Fading signal", studioIds = new[] { "s" } }),
            M2Scenario.Create("w", "video", new { title = "Open water" }),
            M2Scenario.Create("t", "video", new { title = "Transfer target" }));

        // With the default of zero, an archived record stays without limit.
        await world.Admin.ArchiveAsync(ids["k"]);
        Assert.Null(await RetainUntilAsync(share, ids["k"]));
        await share.AdvanceAsync(TimeSpan.FromDays(3650), world.Admin, world.Carla, world.Cleo);
        await share.RunDueActionsAsync();
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["k"]));

        // A video with a confirmed match, a blocked hash, and a match reassigned elsewhere.
        var (freed, blocked, transferred) = (HashScenario.Hash(940), HashScenario.Hash(941), HashScenario.Hash(942));
        var freedVersion = await world.Carla.AddVersionAsync(ids["v"], freed);
        await world.Cleo.ConfirmAsync(ids["v"], freedVersion);
        var blockedVersion = await world.Carla.AddVersionAsync(ids["v"], blocked);
        await world.Carla.AddVersionAsync(ids["v"], transferred);
        await world.Cleo.ReportAsync(ids["v"], blockedVersion, "A known collision.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blocked), new { decision = "block", reason = "Known collision of two films.", expectArchival = false });

        await world.Admin.SetRetentionDaysAsync(30);
        var archived = await world.Admin.ArchiveAsync(ids["v"]);
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30), archived["retainUntil"]!.GetValue<DateTimeOffset>());
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30), (await world.Admin.ArchiveListAsync())["items"]!.AsArray()
            .Single(i => i!["recordId"]!.GetValue<string>() == ids["v"])!["retainUntil"]!.GetValue<DateTimeOffset>());
        await world.Admin.TransferReservedAsync(await HashScenario.LiveAssociationAsync(share, transferred), ids["t"]);
        // The deadline is fixed at archival: the earlier archival stays unlimited.
        Assert.Null(await RetainUntilAsync(share, ids["k"]));

        await share.AdvanceAsync(TimeSpan.FromDays(29), world.Admin, world.Carla, world.Cleo);
        await share.RunDueActionsAsync();
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["v"]));
        await share.AdvanceAsync(TimeSpan.FromDays(2), world.Admin, world.Carla, world.Cleo);
        await share.RunDueActionsAsync();

        // The record is gone for good; its ID stays taken by a tombstone without metadata.
        Assert.Equal("deleted|{}", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT state || '|' || document::text FROM records WHERE id = '{ids["v"]}'"));
        foreach (var table in new[] { "record_revisions", "record_names", "record_links" })
        {
            Assert.Equal(0L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM {table} WHERE record_id = '{ids["v"]}'"));
        }
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["s"]));
        Assert.Equal("done|done", await RetentionActionAsync(share, ids["v"]));
        Assert.Equal(HttpStatusCode.NotFound, (await world.Admin.SendAsync(HttpMethod.Get, $"/api/web/archive/{ids["v"]}")).StatusCode);
        Assert.DoesNotContain((await world.Admin.ArchiveListAsync())["items"]!.AsArray(), i => i!["recordId"]!.GetValue<string>() == ids["v"]);
        Assert.Equal("deleted", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT end_kind FROM record_archivals WHERE record_id = '{ids["v"]}'"));
        Assert.Equal("system|none", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT source || '|' || coalesce(actor_id::text, 'none') FROM audit_log WHERE action = 'archive.record_deleted' AND subject_id = '{ids["v"]}'"));
        Assert.Equal([ids["v"]], images.Released);

        // Only the still-reserved hash is freed, without its confirmations; the block and the transferred match stay.
        Assert.Equal("released", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT ended_kind FROM hash_associations WHERE hash = '{freed}'"));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share,
            $"SELECT count(*) FROM hash_confirmations c JOIN hash_associations a ON a.id = c.association_id WHERE a.video_id = '{ids["v"]}'"));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM hash_blocks WHERE hash = '{blocked}' AND lifted_at IS NULL"));
        Assert.Equal(ids["t"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{transferred}' AND state = 'live'"));
        await world.Carla.AddVersionAsync(ids["w"], freed);
        Assert.Equal(HttpStatusCode.Conflict, (await world.Carla.AddVersionAsync(ids["w"], new { oshash = blocked })).Status);

        // The deadline of the other archival never existed: it is still kept.
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["k"]));
    }

    [Fact]
    [Trait("Case", "M3-11")]
    public async Task Open_reactivation_and_reassignment_requests_defer_deletion_without_moving_the_deadline()
    {
        var (share, _) = await StartAsync(postgres);
        await using var __ = share;
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetRetentionDaysAsync(30);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Lantern festival" }),
            M2Scenario.Create("b", "video", new { title = "Granite steps" }),
            M2Scenario.Create("c", "video", new { title = "River mouth" }));
        var (hashA, hashB) = (HashScenario.Hash(950), HashScenario.Hash(951));
        await world.Carla.AddVersionAsync(ids["a"], hashA);
        await world.Carla.AddVersionAsync(ids["b"], hashB);
        await world.Admin.ArchiveAsync(ids["a"]);
        await world.Admin.ArchiveAsync(ids["b"]);
        var (deadlineA, deadlineB) = (await RetainUntilAsync(share, ids["a"]), await RetainUntilAsync(share, ids["b"]));

        var reactivation = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(ids["a"], "video", 1));
        var reassignment = await world.Cleo.RequestReassignmentAsync(hashB, ids["c"]);

        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Carla, world.Cleo);
        await share.RunDueActionsAsync();
        Assert.Equal(("archived", "archived"), (await HashScenario.RecordStateAsync(share, ids["a"]), await HashScenario.RecordStateAsync(share, ids["b"])));
        Assert.Equal((deadlineA, deadlineB), (await RetainUntilAsync(share, ids["a"]), await RetainUntilAsync(share, ids["b"])));
        Assert.Equal("pending|", await RetentionActionAsync(share, ids["a"]));
        var listed = (await world.Admin.ArchiveListAsync())["items"]!.AsArray().Single(i => i!["recordId"]!.GetValue<string>() == ids["b"])!;
        Assert.Equal((true, true), (listed["expired"]!.GetValue<bool>(), listed["deletionDeferred"]!.GetValue<bool>()));

        // Past the deadline, nobody can start a new reactivation, not even directly.
        Assert.Contains("archive_expired", (await ArchiveScenario.ExpectAsync(world.Admin.TryReactivateAsync(ids["b"]), HttpStatusCode.UnprocessableEntity)).Fields!.Select(f => f.Code));
        var late = await world.Cleo.CreateDraftAsync(ArchiveScenario.Reactivate(ids["b"], "video", 1));
        Assert.Contains((await world.Cleo.PostAsync<JsonObject>($"/api/web/contributions/drafts/{late.Id}/preview", new { version = late.Version }))["errors"]!.AsArray(),
            e => e!["code"]!.GetValue<string>() == "archive_expired");

        // The request that was open in time is still decided normally, and its approval ends the deletion.
        await world.Admin.ApproveAsync(reactivation, 1);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.StartsWith("cancelled", await RetentionActionAsync(share, ids["a"]), StringComparison.Ordinal);

        // Once the reassignment request is withdrawn, the next check deletes the other video.
        await world.Cleo.WithdrawAsync(reassignment);
        share.Clock.Advance(TimeSpan.FromHours(2));
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, ids["b"]));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
    }

    [Fact]
    [Trait("Case", "M3-11")]
    public async Task Two_workers_after_downtime_past_the_deadline_delete_each_record_exactly_once()
    {
        var (share, images) = await StartAsync(postgres);
        await using var _ = share;
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetRetentionDaysAsync(1);
        string[] titles = ["Hollow oak", "Silver birch", "Quiet pine", "Red cedar", "Pale aspen", "Dark yew"];
        var videos = new List<string>();
        for (var i = 0; i < titles.Length; i++)
        {
            var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = titles[i] })))["v"];
            var versionId = await world.Carla.AddVersionAsync(id, HashScenario.Hash(960 + i));
            await world.Cleo.ConfirmAsync(id, versionId);
            await world.Admin.ArchiveAsync(id);
            videos.Add(id);
        }

        // The workers were down for a year; two of them start together.
        share.Clock.Advance(TimeSpan.FromDays(365));
        var processed = await Task.WhenAll(share.RunDueActionsAsync(), share.RunDueActionsAsync());
        Assert.True(processed.Sum() >= videos.Count);

        foreach (var id in videos)
        {
            Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, id));
            Assert.Equal(1L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM audit_log WHERE action = 'archive.record_deleted' AND subject_id = '{id}'"));
            Assert.Equal("done|done", await RetentionActionAsync(share, id));
        }
        Assert.Equal(videos.Order(StringComparer.Ordinal), images.Released.Order(StringComparer.Ordinal));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM hash_associations WHERE state = 'live'"));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM hash_confirmations"));
        Assert.Equal(0, await share.RunDueActionsAsync());
    }

    [Fact]
    [Trait("Case", "M3-11")]
    public async Task An_approved_reactivation_racing_the_deletion_leaves_the_record_published()
    {
        var (share, images) = await StartAsync(postgres);
        await using var _ = share;
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetRetentionDaysAsync(1);
        string[] titles = ["Comet tail", "Moon gate", "Star chart", "Sun dial"];
        foreach (var (title, i) in titles.Select((t, i) => (t, i)))
        {
            var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title })))["v"];
            var hash = HashScenario.Hash(970 + i);
            await world.Carla.AddVersionAsync(id, hash);
            await world.Admin.ArchiveAsync(id);
            var submissionId = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(id, "video", 1));
            await share.AdvanceAsync(TimeSpan.FromDays(2), world.Admin, world.Carla, world.Cleo);

            // The deadline passed while the request was open: the approval and the cleanup worker run at once.
            var approving = world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 });
            var cleaning = share.RunDueActionsAsync();
            await Task.WhenAll(approving, cleaning);
            using var approval = await approving;
            await MemberClient.Expect(approval, HttpStatusCode.OK);
            // A worker that found the record busy checks again shortly and finds the archival ended.
            share.Clock.Advance(TimeSpan.FromMinutes(5));
            await share.RunDueActionsAsync();

            Assert.Equal("published", await HashScenario.RecordStateAsync(share, id));
            Assert.Equal("reactivated", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT end_kind FROM record_archivals WHERE record_id = '{id}'"));
            Assert.Equal(id, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{hash}' AND state = 'live'"));
        }
        Assert.Empty(images.Released);
    }
    [Fact]
    [Trait("Case", "M3-11")]
    public async Task The_deadline_runs_from_the_most_recent_archival_and_only_requests_for_the_records_own_hashes_defer_it()
    {
        var (share, _) = await StartAsync(postgres);
        await using var _share = share;
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetRetentionDaysAsync(30);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Ridge Films" }),
            M2Scenario.Create("x", "video", new { title = "Ridge line" }),
            M2Scenario.Create("y", "video", new { title = "Valley floor" }),
            M2Scenario.Create("z", "video", new { title = "Summit" }));
        await world.Carla.AddVersionAsync(ids["x"], HashScenario.Hash(980));
        var hy = HashScenario.Hash(981);
        await world.Carla.AddVersionAsync(ids["y"], hy);

        // Archived, reactivated after 20 days, and archived again 5 days later: the deadline runs from the second archival.
        await world.Admin.ArchiveAsync(ids["s"]);
        await share.AdvanceAsync(TimeSpan.FromDays(20), world.Admin, world.Carla);
        await world.Admin.ReactivateAsync(ids["s"]);
        await share.AdvanceAsync(TimeSpan.FromDays(5), world.Admin, world.Carla);
        var rearchived = await world.Admin.ArchiveAsync(ids["s"]);
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30), rearchived["retainUntil"]!.GetValue<DateTimeOffset>());

        // Two videos are archived at the same time; only y has an open reassignment request for its own hash.
        await world.Admin.ArchiveAsync(ids["x"]);
        await world.Admin.ArchiveAsync(ids["y"]);
        await world.Cleo.RequestReassignmentAsync(hy, ids["z"]);

        // Thirty-one days after the first archival the studio is still archived.
        await share.AdvanceAsync(TimeSpan.FromDays(6), world.Admin, world.Carla);
        await share.RunDueActionsAsync();
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["s"]));

        // After the new deadline the studio and x are deleted; the request for y's own hash defers y alone.
        await share.AdvanceAsync(TimeSpan.FromDays(25), world.Admin, world.Carla);
        await share.RunDueActionsAsync();
        Assert.Equal(("deleted", "deleted", "archived"), (await HashScenario.RecordStateAsync(share, ids["s"]),
            await HashScenario.RecordStateAsync(share, ids["x"]), await HashScenario.RecordStateAsync(share, ids["y"])));
    }

    [Fact]
    [Trait("Case", "M3-11")]
    public async Task A_changed_retention_applies_to_later_archivals_and_never_moves_a_deadline_already_fixed()
    {
        var (share, _) = await StartAsync(postgres);
        await using var _share = share;
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Thirty days" }),
            M2Scenario.Create("b", "video", new { title = "Ten days" }),
            M2Scenario.Create("c", "video", new { title = "Unlimited" }),
            M2Scenario.Create("d", "video", new { title = "Five days" }));
        async Task<DateTimeOffset?> DeadlineAsync(string id) =>
            (await world.Admin.ArchiveDetailAsync(id))["archival"]!["retainUntil"]?.GetValue<DateTimeOffset>();

        // 30 days: a gets its deadline at archival.
        await world.Admin.SetRetentionDaysAsync(30);
        var archivedA = share.Clock.GetUtcNow();
        Assert.Equal(archivedA.AddDays(30), (await world.Admin.ArchiveAsync(ids["a"]))["retainUntil"]!.GetValue<DateTimeOffset>());

        // Lowered from 30 to 10 a day later: b gets 10 days, a keeps its 30.
        await share.AdvanceAsync(TimeSpan.FromDays(1), world.Admin);
        await world.Admin.SetRetentionDaysAsync(10);
        var archivedB = share.Clock.GetUtcNow();
        Assert.Equal(archivedB.AddDays(10), (await world.Admin.ArchiveAsync(ids["b"]))["retainUntil"]!.GetValue<DateTimeOffset>());
        Assert.Equal(archivedA.AddDays(30), await DeadlineAsync(ids["a"]));

        // Switched to unlimited: c gets no deadline, and a and b keep theirs.
        await world.Admin.SetRetentionDaysAsync(0);
        Assert.Null((await world.Admin.ArchiveAsync(ids["c"]))["retainUntil"]);
        Assert.Equal((archivedA.AddDays(30), archivedB.AddDays(10)), (await DeadlineAsync(ids["a"]), await DeadlineAsync(ids["b"])));

        // Positive again: d gets 5 days, and c stays without a deadline.
        await world.Admin.SetRetentionDaysAsync(5);
        var archivedD = share.Clock.GetUtcNow();
        Assert.Equal(archivedD.AddDays(5), (await world.Admin.ArchiveAsync(ids["d"]))["retainUntil"]!.GetValue<DateTimeOffset>());
        Assert.Null(await DeadlineAsync(ids["c"]));

        // Each record is deleted at its own fixed deadline, whatever the setting says by then.
        async Task<(string?, string?, string?, string?)> StatesAsync() => (await HashScenario.RecordStateAsync(share, ids["a"]),
            await HashScenario.RecordStateAsync(share, ids["b"]), await HashScenario.RecordStateAsync(share, ids["c"]),
            await HashScenario.RecordStateAsync(share, ids["d"]));
        await share.AdvanceAsync(TimeSpan.FromDays(6), world.Admin);
        await share.RunDueActionsAsync();
        Assert.Equal(("archived", "archived", "archived", "deleted"), await StatesAsync());
        await share.AdvanceAsync(TimeSpan.FromDays(5), world.Admin);
        await share.RunDueActionsAsync();
        Assert.Equal(("archived", "deleted", "archived", "deleted"), await StatesAsync());
        await share.AdvanceAsync(TimeSpan.FromDays(20), world.Admin);
        await share.RunDueActionsAsync();
        Assert.Equal(("deleted", "deleted", "archived", "deleted"), await StatesAsync());
        await share.AdvanceAsync(TimeSpan.FromDays(3650), world.Admin);
        await share.RunDueActionsAsync();
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["c"]));
    }
}
