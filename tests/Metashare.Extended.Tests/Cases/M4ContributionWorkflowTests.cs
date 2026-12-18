using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-08: a client submits a video with a new studio and person by temporary references, the member corrects the
/// submission in the web app, the client follows feedback, deadlines, and the final record IDs through paged status
/// changes, revises with a partial change that keeps the web correction, and an expired checkpoint prompts a fresh list.
/// </summary>
public sealed class M4ContributionWorkflowTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-08")]
    public async Task A_client_submits_related_records_follows_feedback_revises_without_losing_web_corrections_and_reads_the_final_ids()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var tag = (await admin.PublishDirectlyAsync(M2Scenario.Create("t", "tag", new { name = "Harbor" })))["t"];
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        // Discover, preview, and submit three related records by temporary references.
        (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        var hash = HashScenario.Hash(801);
        var proposal = ApiItems.Proposal(
            ApiItems.Create("new-video", "video", new
            {
                title = "Harbor Lights",
                publishedOn = "2026-03-14",
                studioIds = new[] { "new-studio" },
                credits = new[] { new { personId = "new-person", role = "Actor" } },
                tagIds = new[] { tag },
            }, new { oshash = hash, label = "1080p", width = 1920, height = 1080, durationSeconds = 1834.5 }),
            ApiItems.Create("new-studio", "studio", new { name = "Northwind Pictures" }),
            ApiItems.Create("new-person", "person", new { name = "Ada Lindqvist" }));
        var preview = (await client.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.True(preview["valid"]!.GetValue<bool>(), preview.ToJsonString());
        Assert.Equal("submit_for_review", preview.Str("outcome"));
        Assert.Equal("manual_decision", preview["review"]!.Str("route"));
        Assert.Equal(3, preview["records"]!.AsArray().Count);
        Assert.Equal("Harbor", preview["linkedRecords"]![tag]!.Str("name"));
        proposal["previewToken"] = preview.Str("previewToken");
        var submitted = (await client.PostAsync("proposals", proposal)).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("submitted", submitted.Str("outcome"));
        Assert.Equal("pending", submitted.Str("status"));
        Assert.Equal(1, submitted["revision"]!.GetValue<int>());
        var id = Guid.Parse(submitted.Str("submissionId"));

        // The list pages with next and ends with a checkpoint; nothing changed since then.
        var listed = (await client.GetAsync("submissions?status=pending&limit=1")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(id.ToString(), listed["items"]![0]!.Str("id"));
        Assert.Equal("awaiting_review", listed["items"]![0]!.Str("phase"));
        Assert.Equal(["new-video", "new-studio", "new-person"], listed["items"]![0]!["records"]!.AsArray().Select(r => r!.Str("ref")));
        Assert.All(listed["items"]![0]!["records"]!.AsArray(), r => Assert.Null(r!["recordId"]));
        Assert.Null(listed["next"]);
        var checkpoint = listed.Str("checkpoint");
        var quiet = (await client.GetAsync($"submission-changes?checkpoint={checkpoint}")).Expect(HttpStatusCode.OK).Json;
        Assert.Empty(quiet["items"]!.AsArray());
        checkpoint = quiet.Str("checkpoint");

        // A reviewer asks for changes: the client sees the feedback, the comment, and the correction deadlines.
        await mona.RequestChangesAsync(id, 1, "Please add the director.");
        var changes = (await client.GetAsync($"submission-changes?checkpoint={checkpoint}")).Expect(HttpStatusCode.OK).Json;
        var change = Assert.Single(changes["items"]!.AsArray())!;
        Assert.Equal(id.ToString(), change.Str("submissionId"));
        var requested = change["events"]!.AsArray().Single(e => e!.Str("kind") == "changes_requested")!;
        Assert.Equal("Please add the director.", requested["comment"]!.Str("body"));
        Assert.Equal("mona", requested["comment"]!["author"]!.Str("username"));
        Assert.Equal("awaiting_corrections", change["submission"]!.Str("phase"));
        Assert.NotNull(change["submission"]!["deadlines"]!["correctionCloseAt"]);
        checkpoint = changes.Str("checkpoint");
        var detail = (await client.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("Please add the director.", detail["changesRequested"]!.Str("reason"));

        // The member corrects the submission in the web app: a description on the video.
        await carla.ReviseAsync(id, 1,
            M2Scenario.Create("new-video", "video", new
            {
                title = "Harbor Lights",
                publishedOn = "2026-03-14",
                description = "A night walk along the harbor.",
                studioIds = new[] { "new-studio" },
                credits = new[] { new { personId = "new-person", role = "Actor" } },
                tagIds = new[] { tag },
            }, versions: new[] { new { oshash = hash, label = "1080p", width = 1920, height = 1080, durationSeconds = 1834.5 } }),
            M2Scenario.Create("new-studio", "studio", new { name = "Northwind Pictures" }),
            M2Scenario.Create("new-person", "person", new { name = "Ada Lindqvist" }));

        // The client reads revision 2 and sends only the changed credits; the description from the web stays.
        detail = (await client.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(2, detail["revision"]!.GetValue<int>());
        Assert.Equal(["api", "web"], detail["revisions"]!.AsArray().Select(r => r!.Str("source")));
        var revised = (await client.PostAsync($"submissions/{id}/revisions", new
        {
            revision = 2,
            items = new[]
            {
                ApiItems.Patch("new-video", new { credits = new[] { new { personId = "new-person", role = "Actor" }, new { personId = "new-person", role = "Director" } } }),
            },
        })).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("revised", revised.Str("outcome"));
        Assert.Equal(3, revised["revision"]!.GetValue<int>());
        detail = (await client.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.OK).Json;
        var video = detail["items"]!.AsArray().Single(i => i!.Str("ref") == "new-video")!;
        Assert.Equal("A night walk along the harbor.", video["document"]!.Str("description"));
        Assert.Equal(2, video["document"]!["credits"]!.AsArray().Count);
        Assert.Single(video["versions"]!.AsArray());
        Assert.Equal(["api", "web", "api"], detail["revisions"]!.AsArray().Select(r => r!.Str("source")));

        // The reviewer approves; the paged changes carry both revisions, the decision, and the permanent IDs.
        await mona.ApproveAsync(id, 3);
        var events = new List<JsonNode>();
        JsonObject page;
        var cursor = $"submission-changes?checkpoint={checkpoint}&limit=1";
        do
        {
            page = (await client.GetAsync(cursor)).Expect(HttpStatusCode.OK).Json;
            foreach (var item in page["items"]!.AsArray())
            {
                events.AddRange(item!["events"]!.AsArray().Select(e => e!));
                if (item["submission"]!.Str("status") == "approved")
                {
                    var records = item["submission"]!["records"]!.AsArray().ToDictionary(r => r!.Str("ref"), r => r!["recordId"]?.GetValue<string>());
                    Assert.All(records.Values, Assert.NotNull);
                    Assert.Equal("Harbor Lights", (await carla.RecordAsync(records["new-video"]!)).Str("title"));
                }
            }
            cursor = page["next"] is JsonValue next ? $"submission-changes?cursor={next.GetValue<string>()}&limit=1" : "";
        }
        while (cursor.Length > 0);
        Assert.Equal(["revised", "revised", "approved"], events.Select(e => e.Str("kind")).Where(k => k != "comment_added"));
        Assert.Equal("approved", events.Single(e => e.Str("kind") == "approved")["decision"]!.Str("outcome"));
        Assert.Equal("manual", events.Single(e => e.Str("kind") == "approved")["decision"]!.Str("method"));
        checkpoint = page.Str("checkpoint");

        // A checkpoint older than seven days has expired; the client lists again for a new one.
        share.Clock.Advance(TimeSpan.FromDays(8));
        (await client.GetAsync($"submission-changes?checkpoint={checkpoint}")).Expect(HttpStatusCode.Gone, "checkpoint_expired");
        var fresh = (await client.GetAsync("submissions")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("approved", fresh["items"]![0]!.Str("status"));
        (await client.GetAsync($"submission-changes?checkpoint={fresh.Str("checkpoint")}")).Expect(HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Case", "M4-08")]
    public async Task An_edit_through_the_api_changes_only_the_named_fields_and_keeps_every_omitted_field_through_publication()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Ada Lindqvist" }),
            M2Scenario.Create("s", "studio", new { name = "Northwind Pictures" }),
            M2Scenario.Create("t", "tag", new { name = "Harbor" }),
            M2Scenario.Create("v", "video", new
            {
                title = "Harbor Lights",
                description = "A walk along the harbor.",
                publishedOn = "2026-03-14",
                externalId1 = "tt0000042",
                studioIds = new[] { "s" },
                tagIds = new[] { "t" },
                credits = new[] { new { personId = "p", role = "Director" } },
            }));
        var video = ids["v"];
        var before = await admin.RecordAsync(video);
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        // The client knows only the description and the release date: it changes one and removes the other explicitly.
        var record = (await client.GetAsync($"records/{video}")).Expect(HttpStatusCode.OK).Json;
        var edit = ApiItems.Proposal(ApiItems.Edit(video, "video", record["revision"]!.GetValue<int>(), new JsonObject
        {
            ["description"] = "A night walk along the harbor.",
            ["publishedOn"] = null,
        }));
        var preview = (await client.PostAsync("proposals/validate", edit, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.True(preview["valid"]!.GetValue<bool>(), preview.ToJsonString());
        var id = (await client.PostAsync("proposals", edit)).Expect(HttpStatusCode.Created).SubmissionId();
        var proposed = (await client.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.OK).Json["items"]![0]!["changes"]!.AsObject();
        Assert.Equal(["description", "publishedOn"], proposed.Select(p => p.Key).Order(StringComparer.Ordinal));

        // After approval, the named fields changed and every omitted field, the profile's external ID included, is kept.
        await mona.ApproveAsync(id, 1);
        var after = await admin.RecordAsync(video);
        Assert.Equal("A night walk along the harbor.", after.Str("description"));
        Assert.Null(after["publishedOn"]);
        foreach (var field in new[] { "title", "externalId1", "studioIds", "tagIds", "credits" })
        {
            Assert.True(JsonNode.DeepEquals(before[field], after[field]), $"{field} changed: {before[field]?.ToJsonString()} -> {after[field]?.ToJsonString()}");
        }
        Assert.Equal("tt0000042", after.Str("externalId1"));
    }
}
