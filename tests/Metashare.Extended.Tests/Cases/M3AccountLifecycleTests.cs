using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3 requests and moderation records across account changes: a suspended member's open archival, reactivation, and
/// reassignment requests follow the rules for every other open submission (kept for manual review or closed with their
/// claims released), demotion to Reader closes them, and final deletion leaves archival, merge, and history actors as
/// Deleted User while reports and confirmations keep no reference to the member.
/// </summary>
public sealed class M3AccountLifecycleTests(PostgresFixture postgres)
{
    private static Task<long> CountAsync(TestShare share, string sql) => ArchiveScenario.CountAsync(share, sql);

    private static Task<string?> StatusAsync(TestShare share, Guid submission) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT status || '|' || coalesce(closed_reason, '-') || '|' || coalesce(manual_review_requirement, '-') FROM submissions WHERE id = '{submission}'");

    private sealed record Requests(Guid Archival, Guid Reactivation, Guid Reassignment)
    {
        public Guid[] All => [Archival, Reactivation, Reassignment];
    }

    private static async Task<Requests> OpenRequestsAsync(MemberClient member, string published, string archived, string hash, string target) =>
        new(await member.RequestArchivalAsync(published),
            await member.SubmitForReviewAsync(ArchiveScenario.Reactivate(archived, "person", 1)),
            await member.RequestReassignmentAsync(hash, target));

    private static Task<long> ClaimsOfAsync(TestShare share, Requests requests) =>
        CountAsync(share, $"SELECT count(*) FROM request_claims WHERE submission_id IN ({string.Join(", ", requests.All.Select(r => $"'{r}'"))})");

    [Fact]
    [Trait("Case", "M3-08")]
    [Trait("Case", "M3-09")]
    [Trait("Case", "M3-10")]
    public async Task Suspension_keeps_or_closes_open_requests_and_demotion_to_Reader_closes_them_releasing_their_claims()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var dora = await share.AddMemberAsync(world.Admin, "contributor", "dora");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p1", "person", new { name = "Aria Lane" }),
            M2Scenario.Create("p2", "person", new { name = "Bram Hale" }),
            M2Scenario.Create("p3", "person", new { name = "Cyra Moss" }),
            M2Scenario.Create("r1", "person", new { name = "Dov Pike" }),
            M2Scenario.Create("r2", "person", new { name = "Edda Rook" }),
            M2Scenario.Create("r3", "person", new { name = "Finn Sorrel" }),
            M2Scenario.Create("za", "video", new { title = "Lost reel" }),
            M2Scenario.Create("zt", "video", new { title = "Found reel" }));
        var hashes = new[] { HashScenario.Hash(91), HashScenario.Hash(92), HashScenario.Hash(93) };
        foreach (var hash in hashes)
        {
            await world.Carla.AddVersionAsync(ids["za"], hash);
        }
        foreach (var archived in new[] { "r1", "r2", "r3", "za" })
        {
            await world.Admin.ArchiveAsync(ids[archived], "Held back for checking.");
        }
        var carla = await OpenRequestsAsync(world.Carla, ids["p1"], ids["r1"], hashes[0], ids["zt"]);
        var cleo = await OpenRequestsAsync(world.Cleo, ids["p2"], ids["r2"], hashes[1], ids["zt"]);
        var doraRequests = await OpenRequestsAsync(dora, ids["p3"], ids["r3"], hashes[2], ids["zt"]);
        Assert.Equal((2L, 2L, 2L), (await ClaimsOfAsync(share, carla), await ClaimsOfAsync(share, cleo), await ClaimsOfAsync(share, doraRequests)));

        // Kept for manual review: the requests stay open with their claims, and a reviewer can still approve them.
        await world.Admin.SuspendAsync(world.Carla.Id(), new { openSubmissions = "keep" });
        foreach (var request in carla.All)
        {
            Assert.Equal("pending|-|author_suspended", await StatusAsync(share, request));
        }
        Assert.Equal(2L, await ClaimsOfAsync(share, carla));
        await world.Admin.ApproveAsync(carla.Archival, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["p1"]));

        // Closed at suspension: the claims are released at once, so another member may ask for the same change.
        await world.Admin.SuspendAsync(world.Cleo.Id(), new { openSubmissions = "close" });
        foreach (var request in cleo.All)
        {
            Assert.Equal("closed|suspension|-", await StatusAsync(share, request));
        }
        Assert.Equal(0L, await ClaimsOfAsync(share, cleo));
        Assert.Equal((0L, "published", "archived"), (await CountAsync(share, $"SELECT count(*) FROM record_locks WHERE record_id = '{ids["r2"]}'"),
            await HashScenario.RecordStateAsync(share, ids["p2"]), await HashScenario.RecordStateAsync(share, ids["r2"])));
        var reserved = (await world.Admin.ArchiveDetailAsync(ids["za"]))["reservedVersions"]!.AsArray();
        Assert.False(reserved.Single(v => v!["oshash"]!.GetValue<string>() == hashes[1])!["reassignmentRequested"]!.GetValue<bool>());
        var followUp = await dora.RequestArchivalAsync(ids["p2"]);

        // Demotion to Reader closes every open request of the member, with its claims and locks.
        await world.Admin.ChangeRoleAsync(dora.Id(), "reader");
        foreach (var request in doraRequests.All.Append(followUp))
        {
            Assert.Equal("closed|demotion|-", await StatusAsync(share, request));
        }
        Assert.Equal((0L, 0L), (await ClaimsOfAsync(share, doraRequests), await CountAsync(share, $"SELECT count(*) FROM request_claims WHERE submission_id = '{followUp}'")));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_locks WHERE record_id = '{ids["r3"]}'"));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM request_claims WHERE submission_id = '{carla.Reassignment}'"));
        Assert.Equal(1L, await CountAsync(share, "SELECT count(*) FROM request_claims"));
        Assert.Equal(1, await IntegrationScenario.StoredNoticeCountAsync(share, dora.Id(), "submission_closed", followUp));
    }

    [Fact]
    [Trait("Case", "M3-11")]
    [Trait("Case", "M3-12")]
    public async Task Final_deletion_shows_archival_merge_and_history_actors_as_Deleted_User_and_detaches_reports_and_confirmations()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("q", "person", new { name = "Gale Thorn" }),
            M2Scenario.Create("r", "person", new { name = "Hale Udo" }),
            M2Scenario.Create("t1", "tag", new { name = "Harbors" }),
            M2Scenario.Create("t2", "tag", new { name = "Ports" }),
            M2Scenario.Create("v", "video", new { title = "Ferry log", tagIds = new[] { "t2" } }));
        var version = await world.Carla.AddVersionAsync(ids["v"], HashScenario.Hash(94), "Broadcast");
        var reportedVersion = await world.Carla.AddVersionAsync(ids["v"], HashScenario.Hash(95));

        // Mona archives, reactivates, merges, edits, confirms, and reports.
        await mona.ArchiveAsync(ids["q"], "Pending a source check.");
        await mona.ArchiveAsync(ids["r"], "Pending a source check.");
        await mona.ReactivateAsync(ids["r"], "Source found.");
        var merge = await mona.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = ids["t1"], retiredId = ids["t2"] });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await mona.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = ids["t1"],
            retiredId = ids["t2"],
            reason = "Same tag twice.",
            previewToken = merge["previewToken"]!.GetValue<string>(),
        }));
        await mona.PublishDirectlyAsync(M2Scenario.Edit(ids["v"], "video", 2, new { title = "Ferry logbook", tagIds = new[] { ids["t1"] } }));
        await mona.ConfirmAsync(ids["v"], version);
        await mona.ReportAsync(ids["v"], reportedVersion, "This file is a different film.");
        var monaId = mona.Id();

        await mona.RequestDeletionAsync();
        await share.AdvanceAsync(TimeSpan.FromDays(15), world.Admin, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM members WHERE id = '{monaId}'"));

        // Archival and reactivation actors show as Deleted User.
        var archived = await world.Admin.ArchiveDetailAsync(ids["q"]);
        Assert.Equal("Deleted User", archived["archival"]!["archivedBy"]!["username"]!.GetValue<string>());
        await world.Admin.ArchiveAsync(ids["r"], "Archived again for a duplicate check.");
        var earlier = (await world.Admin.ArchiveDetailAsync(ids["r"]))["history"]!.AsArray().Single(h => h!["endedAt"] is not null)!;
        Assert.Equal(("Deleted User", "Deleted User"), (earlier["archivedBy"]!["username"]!.GetValue<string>(), earlier["endedBy"]!["username"]!.GetValue<string>()));
        // The merge and the edit stay in the record history, attributed to Deleted User.
        string AuthorOf(JsonObject list, int revision) =>
            list["entries"]!.AsArray().Single(e => e!["revision"]!.GetValue<int>() == revision)!["author"]!["username"]!.GetValue<string>();
        var videoHistory = await world.Reader.JsonAsync($"/api/web/records/{ids["v"]}/history");
        Assert.Equal(("Deleted User", "Deleted User"), (AuthorOf(videoHistory, 2), AuthorOf(videoHistory, 3)));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM record_merges WHERE merged_by = '{monaId}'"));

        // Reports and confirmations keep their effect without a reference to the member.
        Assert.Equal((0L, 0L), (await CountAsync(share, $"SELECT count(*) FROM hash_reports WHERE reporter_id = '{monaId}'"),
            await CountAsync(share, $"SELECT count(*) FROM hash_confirmations WHERE member_id = '{monaId}'")));
        Assert.Equal(1L, await CountAsync(share, "SELECT count(*) FROM hash_confirmations WHERE member_id IS NULL AND removed_at IS NULL"));
        Assert.Equal(1, (await world.Reader.VisibleVersionsAsync(ids["v"]))!.Single(v => v.Id == version).Confirmations);
    }
}
