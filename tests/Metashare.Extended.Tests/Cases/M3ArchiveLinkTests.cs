using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-10 through the moderation, contribution, and review endpoints: a published incoming link blocks archival; a
/// studio whose videos are all archived can be archived while its owner stays published; links to archived records
/// block publication unless the proposal reactivates them; one reactivation request brings back a record together with
/// a new video and an edit under one decision; a video archived after losing its last version needs a new valid hash;
/// and an archival racing an approval that links the record never leaves a published link to an archived record.
/// </summary>
public sealed class M3ArchiveLinkTests(PostgresFixture postgres)
{
    private static async Task<int> ArchivedRevisionAsync(MemberClient contributor, string id) =>
        (await contributor.GetAsync<JsonObject>($"/api/web/archived-records/{id}"))["revision"]!.GetValue<int>();

    private static Task<long> PublishedLinksToArchivedAsync(TestShare share) => ArchiveScenario.CountAsync(share, """
        SELECT count(*) FROM record_links l JOIN records s ON s.id = l.record_id JOIN records t ON t.id = l.target_id
        WHERE s.state = 'published' AND t.state <> 'published'
        """);

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task A_published_incoming_link_blocks_archival_and_a_studio_with_only_archived_videos_can_go_while_its_owner_stays()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Ada Marsh" }),
            M2Scenario.Create("s", "studio", new { name = "Marsh Films", ownerPersonId = "p" }),
            M2Scenario.Create("v", "video", new { title = "Evening tide", studioIds = new[] { "s" } }));

        // The video links the studio, so neither a direct archival nor a request can archive it.
        Assert.Equal("record_referenced", (await ArchiveScenario.ExpectAsync(world.Admin.TryArchiveAsync(ids["s"]), HttpStatusCode.Conflict)).Code);
        Assert.Equal("record_referenced", (await ArchiveScenario.ExpectAsync(world.Carla.TryRequestArchivalAsync(ids["s"]), HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["s"]));

        // Once its only video is archived, the studio can be archived; its owner stays published.
        await world.Admin.ArchiveAsync(ids["v"]);
        await world.Admin.ArchiveAsync(ids["s"]);
        Assert.Equal(("archived", "published"), (await HashScenario.RecordStateAsync(share, ids["s"]), await HashScenario.RecordStateAsync(share, ids["p"])));
        // Links from archived records do not count: the owner can be archived too.
        Assert.Equal(HttpStatusCode.OK, (await world.Admin.TryArchiveAsync(ids["p"])).StatusCode);

        // A new proposal that links the archived studio cannot be published.
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("n", "video", new { title = "Morning fog", studioIds = new[] { ids["s"] } }));
        var preview = await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        var issue = preview["errors"]!.AsArray().Single()!;
        Assert.Equal(("archived_reference", "studioIds[0]"), (issue["code"]!.GetValue<string>(), issue["field"]!.GetValue<string>()));
        Assert.Equal(0L, await PublishedLinksToArchivedAsync(share));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task One_reactivation_request_brings_back_a_record_with_a_new_video_and_an_edit_under_one_decision()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Kestrel Studio" }),
            M2Scenario.Create("e", "video", new { title = "Paper boats" }));
        await world.Admin.ArchiveAsync(ids["s"], "Thought to be defunct.");

        // The duplicate check names the archived studio and offers reactivation.
        var duplicate = await tara.CreateDraftAsync(M2Scenario.Create("x", "studio", new { name = "Kestrel Studio" }));
        var duplicatePreview = await tara.PostAsync<JsonObject>($"/api/web/contributions/drafts/{duplicate.Id}/preview", new { version = duplicate.Version });
        Assert.Contains(duplicatePreview["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() is "name_taken" or "explanation_required");

        // A Trusted Contributor reactivates the studio, adds a video, and links an existing one in one proposal.
        var revision = await ArchivedRevisionAsync(tara, ids["s"]);
        var draft = await tara.CreateDraftAsync(
            ArchiveScenario.Reactivate(ids["s"], "studio", revision, new { name = "Kestrel Studio", alternativeNames = new[] { "Kestrel" } }),
            M2Scenario.Create("n", "video", new { title = "Night ferry", studioIds = new[] { ids["s"] } }),
            M2Scenario.Edit(ids["e"], "video", 1, new { title = "Paper boats", studioIds = new[] { ids["s"] } }));
        var preview = await tara.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        Assert.Empty(preview["errors"]!.AsArray());
        Assert.Equal(("manual_decision", "action_requires_decision"), (preview["review"]!["route"]!.GetValue<string>(), preview["review"]!["reason"]!.GetValue<string>()));
        var submitted = await tara.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Equal(new[] { ids["e"], ids["s"] }.Order(StringComparer.Ordinal), (await M2Scenario.LockedRecordsAsync(share, submitted.SubmissionId)).Order(StringComparer.Ordinal));
        Assert.True((await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{ids["s"]}"))["reactivationOpen"]!.GetValue<bool>());
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["s"]));

        // One decision publishes all three together.
        var decision = await world.Admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["s"]));
        var created = decision.RecordIds!["n"];
        Assert.Equal(ids["s"], (await M2Scenario.RecordAsync(world.Reader, created))["studioIds"]![0]!.GetValue<string>());
        Assert.Equal(ids["s"], (await M2Scenario.RecordAsync(world.Reader, ids["e"]))["studioIds"]![0]!.GetValue<string>());
        Assert.Equal("Kestrel", (await M2Scenario.RecordAsync(world.Reader, ids["s"]))["alternativeNames"]![0]!.GetValue<string>());
        Assert.Equal($"reactivated|{submitted.SubmissionId}", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT end_kind || '|' || ended_submission_id FROM record_archivals WHERE record_id = '{ids["s"]}'"));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task A_video_archived_after_losing_its_last_version_needs_a_new_valid_hash_to_return()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal fire" })))["v"];
        var versionId = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(930));
        var removed = await world.Admin.RemoveVersionDirectlyAsync(videoId, versionId, expectArchival: true, "The file is a different film.");
        Assert.Equal([videoId], removed["archivedVideoIds"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.True((await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{videoId}"))["requiresOshash"]!.GetValue<bool>());

        // Without a new hash neither a request nor a direct reactivation is accepted.
        var revision = await ArchivedRevisionAsync(world.Carla, videoId);
        var bare = await world.Carla.CreateDraftAsync(ArchiveScenario.Reactivate(videoId, "video", revision));
        var barePreview = await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{bare.Id}/preview", new { version = bare.Version });
        Assert.Contains(barePreview["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "oshash_required");
        Assert.Contains("oshash_required", (await ArchiveScenario.ExpectAsync(world.Admin.TryReactivateAsync(videoId), HttpStatusCode.UnprocessableEntity)).Fields!.Select(f => f.Code));
        // A reactivation draft claims its record like an edit draft, so each attempt starts after discarding the last.
        await world.Carla.DiscardDraftAsync(bare.Id);
        // An invalid hash does not count.
        var invalid = await world.Carla.CreateDraftAsync(ArchiveScenario.Reactivate(videoId, "video", revision, versions: new[] { new { oshash = "not-a-hash" } }));
        Assert.NotEmpty((await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{invalid.Id}/preview", new { version = invalid.Version }))["errors"]!.AsArray());
        await world.Carla.DiscardDraftAsync(invalid.Id);

        // With a new valid hash, the request returns the video after a decision.
        var fresh = HashScenario.Hash(931);
        var submissionId = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(videoId, "video", revision, versions: new[] { new { oshash = fresh } }));
        Assert.False(await HashScenario.ResolvesAsync(api, fresh));
        await world.Admin.ApproveAsync(submissionId, 1);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.True(await HashScenario.ResolvesAsync(api, fresh));
        Assert.Equal([fresh], (await world.Reader.VisibleVersionsAsync(videoId))!.Select(v => v.Oshash));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task An_archival_racing_an_approval_that_links_the_record_never_leaves_a_published_link_to_an_archived_record()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        string[] studios = ["Birch Lane", "Cedar Hollow", "Fern Gully", "Maple Ridge", "Willow Bend"];
        string[] videos = ["Autumn signal", "Brass compass", "Coral reef", "Dune shadow", "Ember road"];
        var outcomes = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < studios.Length; round++)
        {
            var studio = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = studios[round] })))["s"];
            var submissionId = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("n", "video", new { title = videos[round], studioIds = new[] { studio } }));

            var responses = await Task.WhenAll(
                world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 }),
                mona.TryArchiveAsync(studio));
            var (approved, archived) = (responses[0].IsSuccessStatusCode, responses[1].IsSuccessStatusCode);
            // Exactly one wins: a published link blocks the archival, and an archived target blocks the approval.
            Assert.True(approved != archived, $"approve {responses[0].StatusCode}, archive {responses[1].StatusCode}");
            Assert.Equal(archived ? "archived" : "published", await HashScenario.RecordStateAsync(share, studio));
            if (approved)
            {
                Assert.Equal("record_referenced", (await MemberClient.ReadError(responses[1], HttpStatusCode.Conflict)).Code);
            }
            else
            {
                Assert.NotEqual("approved", (await world.Carla.OwnAsync(submissionId))["status"]!.GetValue<string>());
            }
            outcomes.Add(approved ? "approved" : "archived");
            Assert.Equal(0L, await PublishedLinksToArchivedAsync(share));
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
        Assert.NotEmpty(outcomes);
    }
    [Fact]
    [Trait("Case", "M3-10")]
    public async Task An_owner_stays_while_a_published_studio_names_them_and_a_failed_combined_reactivation_changes_nothing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Ines Holt" }),
            M2Scenario.Create("s", "studio", new { name = "Holt Pictures", ownerPersonId = "p" }),
            M2Scenario.Create("e", "video", new { title = "Pine ridge" }),
            M2Scenario.Create("x", "video", new { title = "Shale cliffs" }));

        // The published studio names its owner, so the owner cannot be archived.
        Assert.Equal("record_referenced", (await ArchiveScenario.ExpectAsync(world.Admin.TryArchiveAsync(ids["p"]), HttpStatusCode.Conflict)).Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, ids["p"]));

        // A reactivation together with a new video and an edit is submitted for one decision.
        await world.Admin.ArchiveAsync(ids["s"], "Thought to be defunct.");
        var revision = await ArchivedRevisionAsync(tara, ids["s"]);
        var submitted = await tara.SubmitForReviewAsync(
            ArchiveScenario.Reactivate(ids["s"], "studio", revision, new { name = "Holt Pictures", ownerPersonId = ids["p"] }),
            M2Scenario.Create("n", "video", new { title = "Basalt shore", studioIds = new[] { ids["s"] } }),
            M2Scenario.Edit(ids["e"], "video", 1, new { title = "Pine ridge", studioIds = new[] { ids["s"] } }));

        // The owner the reactivated studio names is archived before the decision: approval fails and nothing changes.
        await world.Admin.ArchiveAsync(ids["p"], "Merged elsewhere.");
        var records = await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM records");
        using (var refused = await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submitted}/approve", new { revision = 1 }))
        {
            Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
        }
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["s"]));
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM record_archivals WHERE record_id = '{ids["s"]}' AND ended_at IS NULL"));
        Assert.Equal(records, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM records"));
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Basalt shore'"));
        Assert.Null((await M2Scenario.RecordAsync(world.Reader, ids["e"]))["studioIds"]);
        Assert.Equal("pending", (await tara.OwnAsync(submitted))["status"]!.GetValue<string>());
        Assert.Equal(0L, await PublishedLinksToArchivedAsync(share));
    }

    [Fact]
    [Trait("Case", "M3-10")]
    public async Task Only_the_most_recent_archival_cause_decides_whether_reactivation_needs_a_new_hash()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Ember field" })))["v"];
        var lost = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(960));
        await world.Admin.RemoveVersionDirectlyAsync(videoId, lost, expectArchival: true, "Wrong film.");

        // Reactivated with a new hash, then archived manually: the next reactivation needs no hash.
        await world.Admin.ReactivateAsync(videoId, versions: new[] { new { oshash = HashScenario.Hash(961) } });
        await world.Admin.ArchiveAsync(videoId, "Duplicate record.");
        Assert.False((await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{videoId}"))["requiresOshash"]!.GetValue<bool>());
        await world.Admin.ReactivateAsync(videoId);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal([HashScenario.Hash(961)], (await world.Reader.VisibleVersionsAsync(videoId))!.Select(v => v.Oshash));
    }
}
