using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-08 through the contribution, review, and report endpoints: a video without versions stays visible; removing the
/// last valid version needs a Moderator's or Administrator's decision and archives the video in the same transaction;
/// a replacement in the same operation keeps it visible; previews show the final consequence; a consequence that
/// changes before approval needs a fresh decision, also when the change races the approval; and the archived video
/// leaves browse, search, record pages, and the Metadata Source API while other open edits of it close.
/// </summary>
public sealed class M3ArchivalTests(PostgresFixture postgres)
{
    // Distinct titles: archived records take part in duplicate checks, so similar ones would need an explanation.
    private static readonly string[] LanternTitles = ["Paper lantern", "Glass harbor", "Iron orchard"];

    private static object RemoveVersions(string id, int baseRevision, string title, string[] removed, params string[] added) =>
        new
        {
            @ref = id,
            type = "video",
            action = "edit",
            baseRevision,
            document = new JsonObject { ["title"] = title },
            removedVersions = removed,
            versions = added.Length == 0 ? null : added.Select(h => new { oshash = h }).ToArray(),
        };

    private static async Task<JsonObject> PreviewAsync(MemberClient member, DraftDto draft) =>
        await member.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });

    /// <summary>Whether the video appears on its page, in browse, in link search, and in the Source API catalog and search.</summary>
    private static async Task<bool[]> VisibilityAsync(MemberClient reader, HttpClient api, string videoId, string title)
    {
        var page = await reader.VisibleVersionsAsync(videoId) is not null;
        var browse = (await reader.GetAsync<CatalogPageDto>("/api/web/catalog/videos?pageSize=100")).Items.Any(i => i["id"]!.GetValue<string>() == videoId);
        var browseSearch = (await reader.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?q={Uri.EscapeDataString(title)}")).Items.Any(i => i["id"]!.GetValue<string>() == videoId);
        var links = (await reader.GetAsync<JsonObject>($"/api/web/records/search?type=video&q={Uri.EscapeDataString(title)}"))["items"]!.AsArray()
            .Any(i => i!["id"]!.GetValue<string>() == videoId);
        var catalog = (await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 100 })).Items.Any(i => i["video"]!["id"]!.GetValue<string>() == videoId);
        var search = (await SourceApi.SearchAsync(api, new { collection = "videos", limit = 100, query = title })).Items.Any(i => i["video"]!["id"]!.GetValue<string>() == videoId);
        return [page, browse, browseSearch, links, catalog, search];
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task Removing_the_last_version_needs_a_decision_and_archives_the_video_in_the_same_transaction()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);

        // A video without its first version is visible everywhere.
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Lighthouse keeper" }));
        var videoId = ids["a"];
        Assert.All(await VisibilityAsync(world.Reader, api, videoId, "Lighthouse keeper"), Assert.True);
        var hash = HashScenario.Hash(40);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash);
        await world.Cleo.ConfirmAsync(videoId, versionId);

        // A Trusted Contributor's removal of the last version: the preview shows the archival and a manual decision.
        var draft = await tara.CreateDraftAsync(RemoveVersions(videoId, 1, "Lighthouse keeper", [versionId]));
        var preview = await PreviewAsync(tara, draft);
        Assert.Empty(preview["errors"]!.AsArray());
        var record = preview["records"]!.AsArray().Single()!;
        Assert.Equal("archive_last_version_lost", record["consequence"]!.GetValue<string>());
        Assert.Equal(("remove", versionId), (record["versions"]![0]!["status"]!.GetValue<string>(), record["versions"]![0]!["versionId"]!.GetValue<string>()));
        Assert.Equal(("manual_decision", "action_requires_decision"), (preview["review"]!["route"]!.GetValue<string>(), preview["review"]!["reason"]!.GetValue<string>()));
        Assert.Equal("submit_for_review", preview["outcome"]!.GetValue<string>());
        var submitted = await tara.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        var submissionId = submitted.SubmissionId!.Value;
        Assert.True(await HashScenario.ResolvesAsync(api, hash));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));

        // Approval ends the association and archives the video together.
        await world.Admin.ApproveAsync(submissionId, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal($"last_version_lost|{world.Admin.Id()}|{submissionId}", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT cause || '|' || archived_by || '|' || submission_id FROM record_archivals WHERE record_id = '{videoId}' AND ended_at IS NULL"));
        Assert.Equal("removed|removed", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT a.state || '|' || v.state FROM hash_associations a JOIN video_versions v ON v.video_id = a.video_id AND v.id = a.version_id WHERE a.hash = '{hash}'"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_confirmations WHERE removed_at IS NULL"));

        // The archived video is gone from every published read; its hash no longer resolves.
        Assert.All(await VisibilityAsync(world.Reader, api, videoId, "Lighthouse keeper"), Assert.False);
        Assert.False(await HashScenario.ResolvesAsync(api, hash));
        var totals = (await world.Reader.GetAsync<JsonObject>("/api/web/home"))["totals"]!;
        Assert.Equal((0, 0), (totals["videos"]!.GetValue<int>(), totals["versions"]!.GetValue<int>()));
        // Nothing can be added to it.
        var (addStatus, _, _) = await world.Carla.AddVersionAsync(videoId, new { oshash = HashScenario.Hash(41) });
        Assert.Equal(HttpStatusCode.NotFound, addStatus);
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task A_replacement_in_the_same_operation_keeps_the_video_visible_and_a_moderator_decides_by_carrying_out_the_change()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Clockwork owls" }),
            M2Scenario.Create("b", "video", new { title = "Tin soldier" }));
        var (old, replacement) = (HashScenario.Hash(50), HashScenario.Hash(51));
        var oldVersion = await world.Carla.AddVersionAsync(ids["a"], old);

        // Removing the only version and adding another in one proposal archives nothing: the trusted route applies.
        var draft = await tara.CreateDraftAsync(RemoveVersions(ids["a"], 1, "Clockwork owls", [oldVersion], replacement));
        var preview = await PreviewAsync(tara, draft);
        Assert.Null(preview["records"]![0]!["consequence"]);
        Assert.Equal("publish_directly", preview["review"]!["route"]!.GetValue<string>());
        Assert.Equal("published", (await tara.PreviewAndSubmitAsync(draft)).Outcome);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["a"]));
        Assert.Equal((false, true), (await HashScenario.ResolvesAsync(api, old), await HashScenario.ResolvesAsync(api, replacement)));
        Assert.Equal(replacement, Assert.Single((await world.Reader.VisibleVersionsAsync(ids["a"]))!).Oshash);

        // An Administrator who removes the last version of another video carries out the decision and archives it directly.
        var lastVersion = await world.Carla.AddVersionAsync(ids["b"], HashScenario.Hash(52));
        var own = await world.Admin.CreateDraftAsync(RemoveVersions(ids["b"], 1, "Tin soldier", [lastVersion]));
        var ownPreview = await PreviewAsync(world.Admin, own);
        Assert.Equal(("archive_last_version_lost", "publish_directly"),
            (ownPreview["records"]![0]!["consequence"]!.GetValue<string>(), ownPreview["review"]!["route"]!.GetValue<string>()));
        Assert.Equal("published", (await world.Admin.PreviewAndSubmitAsync(own)).Outcome);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["b"]));
        Assert.Equal("last_version_lost", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT cause FROM record_archivals WHERE record_id = '{ids["b"]}'"));

        // Removing a version that is not published on the video is rejected.
        var wrong = await tara.CreateDraftAsync(RemoveVersions(ids["a"], 2, "Clockwork owls", ["nope"]));
        Assert.Contains((await PreviewAsync(tara, wrong))["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "version_not_found");
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task A_consequence_that_changes_before_approval_needs_a_fresh_decision()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Marble staircase" }));
        var videoId = ids["a"];
        var first = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(60));
        await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(61));
        var second = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(61));

        // The Contributor's removal of one of two versions archives nothing when submitted.
        var submissionId = await world.Carla.SubmitForReviewAsync(RemoveVersions(videoId, 1, "Marble staircase", [first]));
        await world.Cleo.ReportAsync(videoId, (await world.Reader.VisibleVersionsAsync(videoId))!.Single(v => v.Oshash == HashScenario.Hash(61)).Id, "Wrong film.");
        // A report decision removes the other version meanwhile; approval would now archive the video.
        await world.Admin.DecideAsync(second, new { decision = "remove", reason = "Wrong film.", expectArchival = false });

        var changed = await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal("consequence_changed", changed.Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal("pending", (await world.Carla.OwnAsync(submissionId))["status"]!.GetValue<string>());
        Assert.Contains("consequence_changed", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT coalesce(review_issues::text, '') FROM submissions WHERE id = '{submissionId}'"));

        // The fresh decision is made with the new consequence in view and archives the video.
        await world.Admin.ApproveAsync(submissionId, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, videoId));
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task Losing_the_last_version_races_an_approval_and_the_video_is_archived_exactly_once_after_a_fresh_decision()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        for (var round = 0; round < 3; round++)
        {
            var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = LanternTitles[round] }));
            var videoId = ids["a"];
            var (h1, h2) = (HashScenario.Hash(70 + (2 * round)), HashScenario.Hash(71 + (2 * round)));
            var first = await world.Carla.AddVersionAsync(videoId, h1);
            var secondVersion = await world.Carla.AddVersionAsync(videoId, h2);
            var second = await HashScenario.LiveAssociationAsync(share, h2);
            var submissionId = await world.Carla.SubmitForReviewAsync(RemoveVersions(videoId, 1, LanternTitles[round], [first]));
            await world.Cleo.ReportAsync(videoId, secondVersion, "Wrong film.");

            // Both expect no archival; whichever commits second would archive and must not.
            var responses = await Task.WhenAll(
                world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 }),
                mona.TryDecideAsync(second, new { decision = "remove", reason = "Wrong film.", expectArchival = false }));
            var ok = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            var failed = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("consequence_changed", (await MemberClient.ReadError(failed, HttpStatusCode.Conflict)).Code);
            Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
            Assert.Single((await world.Reader.VisibleVersionsAsync(videoId))!);

            // The fresh decision archives the video once.
            if (ok == responses[1])
            {
                await world.Admin.ApproveAsync(submissionId, 1);
            }
            else
            {
                await mona.DecideAsync(second, new { decision = "remove", reason = "Wrong film.", expectArchival = true });
            }
            Assert.Equal("archived", await HashScenario.RecordStateAsync(share, videoId));
            Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM record_archivals WHERE record_id = '{videoId}'"));
            Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM hash_associations WHERE video_id = '{videoId}' AND state = 'live'"));
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task Archival_by_a_report_decision_closes_other_open_edits_of_the_video_and_informs_their_authors()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Beacon" }),
            M2Scenario.Create("b", "video", new { title = "Relay notes" }));
        var hash = HashScenario.Hash(80);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        // Cleo's open edit covers both videos and holds both locks.
        var open = await world.Cleo.SubmitForReviewAsync(
            M2Scenario.Edit(ids["a"], "video", 1, new { title = "Beacon (1958)" }),
            M2Scenario.Edit(ids["b"], "video", 1, new { title = "Relay notes (1960)" }));
        await world.Reader.ReportAsync(ids["a"], versionId, "Wrong film.");

        // The decision screen shows the archival; a decision that did not see it fails.
        Assert.True((await world.Admin.ReportedMatchAsync(association))["archivesVideo"]!.GetValue<bool>());
        Assert.Equal("consequence_changed", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{association}/decide",
            new { decision = "remove", reason = "Wrong film.", expectArchival = false }, HttpStatusCode.Conflict)).Code);
        var decided = await world.Admin.DecideAsync(association, new { decision = "remove", reason = "Wrong film.", expectArchival = true });
        Assert.Equal([ids["a"]], decided["archivedVideoIds"]!.AsArray().Select(v => v!.GetValue<string>()));

        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["a"]));
        var own = await world.Cleo.OwnAsync(open);
        Assert.Equal("closed", own["status"]!.GetValue<string>());
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        var notice = Assert.Single(await world.Cleo.NoticesAsync("submission_closed", open));
        Assert.Equal(("archival", ids["a"]), (notice["data"]!["reason"]!.GetValue<string>(), notice["data"]!["recordId"]!.GetValue<string>()));
        // Nothing of the closed edit was published; the other video is editable again.
        Assert.Equal("Relay notes", (await M2Scenario.RecordAsync(world.Reader, ids["b"]))["title"]!.GetValue<string>());
        await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Relay notes (restored)" }));
    }
    [Fact]
    [Trait("Case", "M3-08")]
    public async Task Reassigning_or_blocking_the_last_version_archives_the_video_in_the_same_decision()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Pebble beach" }),
            M2Scenario.Create("b", "video", new { title = "Quarry lake" }),
            M2Scenario.Create("c", "video", new { title = "Saltmarsh" }));
        var (a, b, c) = (ids["a"], ids["b"], ids["c"]);
        var (moving, blocking) = (HashScenario.Hash(90), HashScenario.Hash(91));
        var movingVersion = await world.Carla.AddVersionAsync(a, moving);
        await world.Reader.ConfirmAsync(a, movingVersion);
        var blockingVersion = await world.Carla.AddVersionAsync(c, blocking);
        await world.Cleo.ReportAsync(a, movingVersion, "This file is the other film.", b);
        await world.Cleo.ReportAsync(c, blockingVersion, "Two films share this hash.");

        // Reassignment of the only version: the decision states the archival and the source is archived at once.
        var movingAssociation = await HashScenario.LiveAssociationAsync(share, moving);
        Assert.True((await world.Admin.ReportedMatchAsync(movingAssociation))["archivesVideo"]!.GetValue<bool>());
        Assert.Equal("consequence_changed", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/match-reports/{movingAssociation}/decide",
            new { decision = "reassign", reason = "Belongs to the other film.", expectArchival = false, targetVideoId = b }, HttpStatusCode.Conflict)).Code);
        var reassigned = await world.Admin.DecideAsync(movingAssociation,
            new { decision = "reassign", reason = "Belongs to the other film.", expectArchival = true, targetVideoId = b });
        Assert.Equal([a], reassigned["archivedVideoIds"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, a));
        Assert.Equal("last_version_lost", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT cause FROM record_archivals WHERE record_id = '{a}' AND ended_at IS NULL"));
        var moved = Assert.Single((await world.Reader.VisibleVersionsAsync(b))!);
        Assert.Equal((moving, 0), (moved.Oshash, moved.Confirmations));

        // Blocking the only version archives the video the same way.
        var blocked = await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blocking),
            new { decision = "block", reason = "Known collision.", expectArchival = true });
        Assert.Equal([c], blocked["archivedVideoIds"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, c));
        Assert.Equal("last_version_lost", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT cause FROM record_archivals WHERE record_id = '{c}' AND ended_at IS NULL"));
        Assert.Null(await world.Reader.VisibleVersionsAsync(c));
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task An_archival_that_no_longer_follows_at_approval_needs_a_fresh_decision_and_keeps_the_video_published()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Thistle down" })))["a"];
        var only = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(92));

        // Submitted as a removal of the last version, the proposal would archive the video.
        var submissionId = await world.Carla.SubmitForReviewAsync(RemoveVersions(videoId, 1, "Thistle down", [only]));
        // Another member adds a version meanwhile, so approval would no longer archive anything.
        await world.Cleo.AddVersionAsync(videoId, HashScenario.Hash(93));

        Assert.Equal("consequence_changed", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve",
            new { revision = 1 }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal(2, (await world.Reader.VisibleVersionsAsync(videoId))!.Count);

        // The fresh decision removes the version and the video stays published with the other one.
        await world.Admin.ApproveAsync(submissionId, 1);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal(HashScenario.Hash(93), Assert.Single((await world.Reader.VisibleVersionsAsync(videoId))!).Oshash);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM record_archivals WHERE record_id = '{videoId}'"));
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task Automatic_approval_never_archives_a_video_and_leaves_the_changed_consequence_to_a_reviewer()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(hours: 24);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Fern hollow" })))["a"];
        var first = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(94));
        var second = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(95));

        // Removing one of two versions is eligible for automatic approval.
        var submissionId = await world.Carla.SubmitForReviewAsync(RemoveVersions(videoId, 1, "Fern hollow", [first]));
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, submissionId));

        // A Moderator removes the other version meanwhile; the timed approval would now archive the video.
        await world.Admin.RemoveVersionDirectlyAsync(videoId, second, expectArchival: false, "Wrong film.");
        share.Clock.Advance(TimeSpan.FromHours(25));
        await share.RunDueActionsAsync();

        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Single((await world.Reader.VisibleVersionsAsync(videoId))!);
        var stored = await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT status || '|' || coalesce(auto_approve_at::text, 'none') || '|' || coalesce(review_issues::text, '') FROM submissions WHERE id = '{submissionId}'");
        Assert.StartsWith("pending|none|", stored, StringComparison.Ordinal);
        Assert.Contains("consequence_changed", stored, StringComparison.Ordinal);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM record_archivals WHERE record_id = '{videoId}'"));
    }
}
