using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-07 through the web endpoints: a version added while the video's metadata is locked survives the later
/// publication with its confirmations; a pending proposal reuses an identical association that went live meanwhile and
/// is blocked as a whole by one that went live elsewhere; several reports on one association get one decision, even
/// when reports and decisions race; and dismissal, removal, reassignment, blocking, and lifting a block each take effect
/// with a recorded reason, server-side permission checks, and notices to the reporters.
/// </summary>
public sealed class M3HashModerationTests(PostgresFixture postgres)
{
    private static object EditWithVersions(string id, int baseRevision, string title, params string[] hashes) =>
        new { @ref = id, type = "video", action = "edit", baseRevision, document = new JsonObject { ["title"] = title }, versions = hashes.Select(h => new { oshash = h }).ToArray() };

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task A_version_added_while_the_metadata_is_locked_survives_the_later_publication_with_its_confirmations()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Carla, world.Admin, "Signal study");
        var pending = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(videoId, "video", 1, new { title = "Signal study (1962)" }));
        Assert.Equal([videoId], await M2Scenario.LockedRecordsAsync(share));

        var hash = HashScenario.Hash(10);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash);
        await world.Reader.ConfirmAsync(videoId, versionId);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        Assert.True(await HashScenario.ResolvesAsync(api, hash));

        await world.Admin.ApproveAsync(pending, 1);
        var record = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal("Signal study (1962)", record.Document["title"]!.GetValue<string>());
        var version = Assert.Single(record.Versions!);
        Assert.Equal((versionId, hash, 1), (version.Id, version.Oshash, version.Confirmations));
        Assert.True(await HashScenario.ResolvesAsync(api, hash));
    }

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task A_pending_proposal_reuses_an_identical_live_association_and_a_different_target_blocks_it_as_a_whole()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Relay notes" }),
            M2Scenario.Create("b", "video", new { title = "Beacon" }));
        var (a, b) = (ids["a"], ids["b"]);

        // The same hash goes live on the same video while the proposal waits: approval reuses the association.
        var same = HashScenario.Hash(11);
        var reusing = await world.Carla.SubmitForReviewAsync(EditWithVersions(a, 1, "Relay notes (restored)", same));
        var liveVersion = await world.Cleo.AddVersionAsync(a, same);
        await world.Reader.ConfirmAsync(a, liveVersion);
        await world.Admin.ApproveAsync(reusing, 1);
        var version = Assert.Single((await world.Reader.VisibleVersionsAsync(a))!);
        Assert.Equal((liveVersion, 1), (version.Id, version.Confirmations));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM hash_associations WHERE hash = '{same}'"));

        // Another hash goes live on a different video: the whole proposal is blocked and nothing of it is published.
        var other = HashScenario.Hash(12);
        var extra = HashScenario.Hash(13);
        var blocked = await world.Carla.SubmitForReviewAsync(EditWithVersions(a, 2, "Relay notes (second cut)", other, extra));
        await world.Cleo.AddVersionAsync(b, other);
        var error = await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{blocked}/approve", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal("hash_conflict", error.Code);
        Assert.Equal("Relay notes (restored)", (await M2Scenario.RecordAsync(world.Reader, a))["title"]!.GetValue<string>());
        Assert.Single((await world.Reader.VisibleVersionsAsync(a))!);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM hash_associations WHERE hash = '{extra}'"));
        Assert.Equal(b, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{other}' AND state = 'live'"));
        Assert.Equal("pending", (await world.Carla.OwnAsync(blocked))["status"]!.GetValue<string>());

        // A new proposal that claims the hash for another video is blocked at preview already.
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("c", "video", new { title = "Tin soldier" }, versions: new[] { new { oshash = other } }));
        var preview = await world.Carla.PreviewAsync(draft);
        Assert.Null(preview.PreviewToken);
        Assert.Contains(preview.Errors, e => e.Code == "hash_conflict");
    }

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task Racing_reports_on_one_association_get_one_decision_and_a_competing_decision_fails()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Glass harbor" }),
            M2Scenario.Create("b", "video", new { title = "Marble staircase" }));
        var hash = HashScenario.Hash(20);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);
        await world.Carla.AddVersionAsync(ids["a"], HashScenario.Hash(21));
        var association = await HashScenario.LiveAssociationAsync(share, hash);

        // Two members report at the same time; a repeated report updates the reporter's open report.
        var reports = await Task.WhenAll(
            world.Cleo.TryReportAsync(ids["a"], versionId, "This file is the trailer, not the film."),
            world.Reader.TryReportAsync(ids["a"], versionId, "The file shows a different film.", ids["b"]));
        Assert.All(reports, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var cleoReport = Guid.Parse((await MemberClient.Read<JsonObject>(reports[0]))["id"]!.GetValue<string>());
        var rheaReport = Guid.Parse((await MemberClient.Read<JsonObject>(reports[1]))["id"]!.GetValue<string>());
        using (var repeat = await world.Cleo.TryReportAsync(ids["a"], versionId, "It is the theatrical trailer."))
        {
            Assert.Equal((HttpStatusCode.OK, "updated"), (repeat.StatusCode, (await MemberClient.Read<JsonObject>(repeat))["outcome"]!.GetValue<string>()));
        }

        // Pending reports change neither availability nor confidence. The queue shows one entry with both reports.
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, hash));
        var queue = await mona.GetAsync<JsonObject>("/api/web/review/match-reports");
        var entry = Assert.Single(queue["items"]!.AsArray());
        Assert.Equal((association, 2), (entry!["associationId"]!.GetValue<long>(), entry["openReports"]!.GetValue<int>()));
        var detail = await mona.ReportedMatchAsync(association);
        Assert.Equal(("carla", "contributor", false), (detail["supplier"]!["username"]!.GetValue<string>(), detail["supplierRole"]!.GetValue<string>(), detail["archivesVideo"]!.GetValue<bool>()));
        Assert.Equal("It is the theatrical trailer.", detail["reports"]!.AsArray().Single(r => r!["reporter"]!["username"]!.GetValue<string>() == "cleo")!["explanation"]!.GetValue<string>());

        // Two reviewers decide at the same time: exactly one decision takes effect.
        var decisions = await Task.WhenAll(
            world.Admin.TryDecideAsync(association, new { decision = "remove", reason = "The file is a trailer.", expectArchival = false }),
            mona.TryDecideAsync(association, new { decision = "dismiss", reason = "The match is correct." }));
        var winner = Assert.Single(decisions, d => d.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(decisions, d => d.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("no_open_reports", (await MemberClient.ReadError(loser, HttpStatusCode.Conflict)).Code);
        var decided = await MemberClient.Read<JsonObject>(winner);
        Assert.Equal(2, decided["resolvedReports"]!.GetValue<int>());
        var outcome = decided["decision"]!.GetValue<string>() == "remove" ? "removed" : "dismissed";

        // Both reports carry the one outcome and reason; each reporter is told once, without the other reporter.
        Assert.Equal([outcome, outcome], [await HashScenario.ReportStatusAsync(share, cleoReport), await HashScenario.ReportStatusAsync(share, rheaReport)]);
        Assert.Single(await world.Cleo.NoticesAsync("hash_report_decided", cleoReport));
        Assert.Single(await world.Reader.NoticesAsync("hash_report_decided", rheaReport));
        var own = await world.Reader.GetAsync<JsonObject>($"/api/web/match-reports/{rheaReport}");
        Assert.Equal(outcome, own["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(own["decisionReason"]!.GetValue<string>()));
        Assert.DoesNotContain("cleo", own.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(outcome == "removed", !await HashScenario.ResolvesAsync(api, hash));
        Assert.Empty((await mona.GetAsync<JsonObject>("/api/web/review/match-reports"))["items"]!.AsArray());
    }

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task Dismissal_removal_reassignment_blocking_and_lifting_a_block_take_effect_with_a_reason()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor lights" }),
            M2Scenario.Create("b", "video", new { title = "Paper lantern" }));
        var (a, b) = (ids["a"], ids["b"]);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var anchor = await world.Carla.AddVersionAsync(a, HashScenario.Hash(30));
        var hashes = new[] { HashScenario.Hash(31), HashScenario.Hash(32), HashScenario.Hash(33), HashScenario.Hash(34) };
        var versions = new List<string>();
        foreach (var hash in hashes)
        {
            versions.Add(await world.Carla.AddVersionAsync(a, hash, "Upload"));
        }
        await world.Cleo.ConfirmAsync(a, versions[2]);
        var reportIds = new List<Guid>();
        for (var i = 0; i < hashes.Length; i++)
        {
            reportIds.Add(await world.Cleo.ReportAsync(a, versions[i], $"Report {i}: wrong film."));
        }
        var associations = new List<long>();
        foreach (var hash in hashes)
        {
            associations.Add(await HashScenario.LiveAssociationAsync(share, hash));
        }

        // Only Moderators and Administrators review reports, and only in the web app.
        await world.Carla.FailAsync(HttpMethod.Get, "/api/web/review/match-reports", null, HttpStatusCode.Forbidden);
        await world.Reader.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{associations[0]}/decide", new { decision = "dismiss", reason = "No." }, HttpStatusCode.Forbidden);
        // A reason is required, and every decision except dismissal states the consequence the reviewer saw.
        Assert.Equal("reason", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{associations[0]}/decide", new { decision = "dismiss" }, HttpStatusCode.UnprocessableEntity)).Fields!.Single().Field);
        Assert.Equal("expectArchival", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{associations[1]}/decide",
            new { decision = "remove", reason = "Wrong film." }, HttpStatusCode.UnprocessableEntity)).Fields!.Single().Field);
        Assert.Equal("consequence_changed", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{associations[1]}/decide",
            new { decision = "remove", reason = "Wrong film.", expectArchival = true }, HttpStatusCode.Conflict)).Code);

        // Dismissal: the match stays as it was.
        await world.Admin.DecideAsync(associations[0], new { decision = "dismiss", reason = "The match is correct." });
        Assert.True(await HashScenario.ResolvesAsync(api, hashes[0]));
        Assert.Equal("dismissed", await HashScenario.ReportStatusAsync(share, reportIds[0]));

        // Removal: the hash stops resolving and the version leaves the video; the history keeps who and why.
        await world.Admin.DecideAsync(associations[1], new { decision = "remove", reason = "Wrong film.", expectArchival = false });
        Assert.False(await HashScenario.ResolvesAsync(api, hashes[1]));
        Assert.DoesNotContain((await world.Reader.VisibleVersionsAsync(a))!, v => v.Id == versions[1]);
        Assert.Equal("removed|removed|Wrong film.", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT state || '|' || ended_kind || '|' || ended_reason FROM hash_associations WHERE id = {associations[1]}"));
        Assert.Equal("Wrong film.", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT decision_reason FROM hash_reports WHERE id = '{reportIds[1]}'"));
        // A removed match can be confirmed or reported no longer.
        Assert.Equal("match_not_found", (await M2Scenario.ExpectErrorAsync(await world.Reader.TryConfirmAsync(a, versions[1]), HttpStatusCode.NotFound)).Code);

        // Reassignment: the hash moves to a new version of the other video in one step and starts without confirmations.
        await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{associations[2]}/decide",
            new { decision = "reassign", reason = "Belongs to the other film.", expectArchival = false, targetVideoId = a }, HttpStatusCode.UnprocessableEntity);
        var reassigned = await world.Admin.DecideAsync(associations[2], new { decision = "reassign", reason = "Belongs to the other film.", expectArchival = false, targetVideoId = b, label = "Moved" });
        var newVersion = reassigned["newVersionId"]!.GetValue<string>();
        var (status, match) = await SourceApi.LookupAsync(api, hashes[2]);
        Assert.Equal((HttpStatusCode.OK, b), (status, match!["document"]!["video"]!["id"]!.GetValue<string>()));
        var moved = Assert.Single((await world.Reader.VisibleVersionsAsync(b))!);
        Assert.Equal((newVersion, "Moved", 0), (moved.Id, moved.Label, moved.Confirmations));
        Assert.DoesNotContain((await world.Reader.VisibleVersionsAsync(a))!, v => v.Id == versions[2]);
        Assert.Equal("reassigned", await HashScenario.ReportStatusAsync(share, reportIds[2]));

        // Blocking: the hash stops resolving and cannot be assigned anywhere, standalone or in a proposal.
        await world.Admin.DecideAsync(associations[3], new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        Assert.False(await HashScenario.ResolvesAsync(api, hashes[3]));
        var (blockedStatus, _, blockedError) = await world.Carla.AddVersionAsync(b, new { oshash = hashes[3] });
        Assert.Equal((HttpStatusCode.Conflict, "hash_blocked"), (blockedStatus, blockedError!.Code));
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("c", "video", new { title = "Clockwork owls" }, versions: new[] { new { oshash = hashes[3] } }));
        Assert.Contains((await world.Carla.PreviewAsync(draft)).Errors, e => e.Code == "hash_blocked");
        var blocks = await world.Admin.GetAsync<JsonObject>("/api/web/review/hash-blocks");
        var block = Assert.Single(blocks["items"]!.AsArray());
        Assert.Equal((hashes[3], true, "Known collision of two films."), (block!["oshash"]!.GetValue<string>(), block["active"]!.GetValue<bool>(), block["reason"]!.GetValue<string>()));
        var blockId = block["id"]!.GetValue<long>();

        // Lifting the block: a reason is required, nothing is restored, and the hash can be assigned again.
        await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/review/hash-blocks/{blockId}/lift", new { reason = "Resolved." }, HttpStatusCode.Forbidden);
        await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/hash-blocks/{blockId}/lift", new { }, HttpStatusCode.UnprocessableEntity);
        var lifted = await world.Admin.PostAsync<JsonObject>($"/api/web/review/hash-blocks/{blockId}/lift", new { reason = "The collision was resolved." });
        Assert.Equal((false, ShareScenario.AdministratorName), (lifted["active"]!.GetValue<bool>(), lifted["liftedBy"]!["username"]!.GetValue<string>()));
        Assert.Equal("block_already_lifted", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/hash-blocks/{blockId}/lift", new { reason = "Again." }, HttpStatusCode.Conflict)).Code);
        Assert.False(await HashScenario.ResolvesAsync(api, hashes[3]));
        Assert.Empty((await world.Admin.GetAsync<JsonObject>("/api/web/review/hash-blocks"))["items"]!.AsArray());
        Assert.Single((await world.Admin.GetAsync<JsonObject>("/api/web/review/hash-blocks?includeLifted=true"))["items"]!.AsArray());
        await world.Carla.AddVersionAsync(b, hashes[3]);
        Assert.True(await HashScenario.ResolvesAsync(api, hashes[3]));

        // Every reporter heard each outcome; the untouched anchor version still resolves.
        Assert.Equal(4, (await world.Cleo.NoticesAsync("hash_report_decided")).Count);
        Assert.Equal(4, (await world.Cleo.GetAsync<JsonObject>("/api/web/match-reports"))["items"]!.AsArray().Count);
        Assert.Contains((await world.Reader.VisibleVersionsAsync(a))!, v => v.Id == anchor);
    }
}
