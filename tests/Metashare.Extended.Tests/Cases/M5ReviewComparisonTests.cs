using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-07 server rules: a multi-record submission keeps its comments on the revision they were written on across
/// resubmissions in the web app and the Contribution API, and the preferred reviewer gets the personal notice only
/// while still eligible, while every other eligible reviewer can decide.
/// </summary>
public sealed class M5ReviewComparisonTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M5-07")]
    public async Task Comments_on_a_multi_record_submission_stay_with_the_revision_they_were_written_on()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Ferry crossing" })))["v"];

        // One submission edits the video and proposes a new studio it links.
        object[] Revision(string title, string studio) =>
        [
            M2Scenario.Edit(video, "video", 1, new { title, studioIds = new[] { "s" } }),
            M2Scenario.Create("s", "studio", new { name = studio }),
        ];
        var id = await world.Carla.SubmitForReviewAsync(Revision("Ferry crossing (1961)", "Harbour Pictures"));
        var review = await maya.ReviewAsync(id);
        Assert.Equal(2, review["comparison"]!.AsArray().Count);
        Assert.Equal(["create", "edit"], review["comparison"]!.AsArray().Select(r => r!["action"]!.GetValue<string>()).Order());

        // Maya comments on the studio name, on the video title, and in general, then requests changes.
        await maya.CommentAsync(id, "Is it Harbour or Harbor?", asReviewer: true, target: new { @ref = "s", field = "name" });
        await maya.CommentAsync(id, "Is the year part of the title?", asReviewer: true, target: new { @ref = video, field = "title" });
        await maya.CommentAsync(id, "Thanks for adding the studio.", asReviewer: true);
        var unknownTarget = await maya.FailPostAsync($"/api/web/review/submissions/{id}/comments", new { body = "?", target = new { @ref = "x9" } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("unknown_reference", unknownTarget.Fields!.Single().Code);
        await maya.RequestChangesAsync(id, 1, "Use the studio's registered name.");

        // Carla revises the studio name and replies on the new revision without answering every comment.
        await world.Carla.ReviseAsync(id, 1, Revision("Ferry crossing (1961)", "Harbor Pictures Ltd."));
        await world.Carla.CommentAsync(id, "Renamed to the registered name.", asReviewer: false);

        static (int Revision, string? Ref, string? Field, string Kind) Shape(JsonNode? c) => (
            c!["revision"]!.GetValue<int>(), c["target"]?["ref"]?.GetValue<string>(), c["target"]?["field"]?.GetValue<string>(), c["kind"]!.GetValue<string>());
        static string[] Shapes(JsonObject page) => [.. page["items"]!.AsArray().Select(Shape).Select(s => s.ToString()).Order(StringComparer.Ordinal)];

        var expected = new[]
        {
            (1, (string?)"s", (string?)"name", "comment"),
            (1, (string?)video, (string?)"title", "comment"),
            (1, (string?)null, (string?)null, "comment"),
            (1, (string?)null, (string?)null, "changes_requested"),
            (2, (string?)null, (string?)null, "comment"),
        }.Select(s => s.ToString()).Order(StringComparer.Ordinal).ToArray();
        var reviewer = await maya.GetAsync<JsonObject>($"/api/web/review/submissions/{id}/comments");
        Assert.Equal(expected, Shapes(reviewer));
        var author = await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/submissions/{id}/comments");
        Assert.Equal(expected, Shapes(author));
        using var api = share.NewApiClient((await world.Carla.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions")).Secret);
        using (var response = await api.GetAsync($"/api/contributions/v1/submissions/{id}/comments", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var items = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["items"]!.AsArray();
            Assert.Equal(expected, Shapes(new JsonObject { ["items"] = items.DeepClone() }));
        }

        // The review page now shows revision 2 with the renamed studio, while the old comment keeps revision 1.
        var current = await maya.ReviewAsync(id);
        Assert.Equal(2, current["revision"]!.GetValue<int>());
        Assert.Contains("Harbor Pictures Ltd.", current["comparison"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(2, current["revisions"]!.AsArray().Count);

        // Approval publishes both records together; the thread is unchanged.
        var decision = await world.Admin.ApproveAsync(id, 2);
        Assert.Equal(2, decision.RecordIds!.Count);
        Assert.Equal(expected, Shapes(await maya.GetAsync<JsonObject>($"/api/web/review/submissions/{id}/comments")));
    }

    [Fact]
    [Trait("Case", "M5-07")]
    public async Task Resubmission_notifies_the_preferred_reviewer_only_while_eligible_and_any_eligible_reviewer_can_decide()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var mo = await share.AddModeratorAsync(world.Admin, "moritz");
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Night tram" })))["v"];
        var baseRevision = 1;

        async Task<Guid> ReturnedByMayaAsync(string title)
        {
            var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", baseRevision, new { title }));
            await maya.RequestChangesAsync(id, 1, "Check the title.");
            return id;
        }

        // Eligible: Maya gets the personal notice, the others the general one; Mo decides without waiting for Maya.
        var first = await ReturnedByMayaAsync("Night tram (1958)");
        await world.Carla.ReviseAsync(first, 1, M2Scenario.Edit(video, "video", baseRevision, new { title = "Night tram, 1958" }));
        Assert.Single(await maya.NoticesAsync("review_resubmitted_to_you", first));
        Assert.Empty(await maya.NoticesAsync("review_revised", first));
        Assert.Single(await mo.NoticesAsync("review_revised", first));
        Assert.Single(await world.Admin.NoticesAsync("review_revised", first));
        var queued = (await mo.QueueAsync())["items"]!.AsArray().Single(i => i!["id"]!.GetValue<string>() == first.ToString());
        Assert.Equal("maya", queued!["preferredReviewer"]!["username"]!.GetValue<string>());
        await mo.ApproveAsync(first, 2);
        baseRevision++;

        // Demoted to Trusted Contributor: no personal notice, no general one either; the others are told and decide.
        var second = await ReturnedByMayaAsync("Night tram at dusk");
        await world.Admin.ChangeRoleAsync(maya.Id(), "trusted_contributor");
        await world.Carla.ReviseAsync(second, 1, M2Scenario.Edit(video, "video", baseRevision, new { title = "Night tram at dusk (1958)" }));
        Assert.DoesNotContain(await maya.NoticesAsync(), n => n["subjectId"]?.GetValue<string>() == second.ToString() && n["kind"]!.GetValue<string>() is "review_revised" or "review_resubmitted_to_you");
        Assert.Single(await mo.NoticesAsync("review_revised", second));
        await maya.ExpectStatusAsync(HttpMethod.Post, $"/api/web/review/submissions/{second}/approve", new { revision = 2 }, HttpStatusCode.Forbidden);
        await world.Admin.ApproveAsync(second, 2);
        baseRevision++;
        await world.Admin.ChangeRoleAsync(maya.Id(), "moderator");

        // Suspended: no personal notice while suspended; the others decide.
        var third = await ReturnedByMayaAsync("Night tram in rain");
        await world.Admin.SuspendAsync(maya.Id(), new { openSubmissions = "keep" });
        await world.Carla.ReviseAsync(third, 1, M2Scenario.Edit(video, "video", baseRevision, new { title = "Night tram in rain (1958)" }));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM notifications WHERE member_id = '{maya.Id()}' AND subject_id = '{third}' AND kind IN ('review_revised', 'review_resubmitted_to_you')"));
        Assert.Single(await mo.NoticesAsync("review_revised", third));
        await mo.ApproveAsync(third, 2);
        baseRevision++;
        await world.Admin.LiftSuspensionAsync(maya.Id());
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM notifications WHERE member_id = '{maya.Id()}' AND subject_id = '{third}' AND kind IN ('review_revised', 'review_resubmitted_to_you')"));
    }

    [Fact]
    [Trait("Case", "M5-07")]
    public async Task Comparisons_name_linked_records_also_a_removed_credit_for_the_author_and_the_reviewer()
    {
        // Found in the M5-05 review: replacing a credit showed the removed person, and on the author's submission page
        // every linked person, as a record ID instead of a name.
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("ruiz", "person", new { name = "Ana Ruiz" }),
            M2Scenario.Create("rios", "person", new { name = "Ana Rios" }),
            M2Scenario.Create("v", "video", new { title = "Harbor Lights", credits = new[] { new { personId = "ruiz", role = "Actor" } } }));
        var (ruiz, rios, video) = (ids["ruiz"], ids["rios"], ids["v"]);
        object Edit() => M2Scenario.Edit(video, "video", 1, new { title = "Harbor Lights", credits = new[] { new { personId = rios, role = "Actor" } } });

        void AssertNames(JsonNode? linked, string where)
        {
            Assert.True(linked is JsonObject, $"{where}: no linked records");
            Assert.Equal("Ana Ruiz", linked![ruiz]?["name"]?.GetValue<string>());
            Assert.Equal("Ana Rios", linked[rios]?["name"]?.GetValue<string>());
            Assert.Equal("person", linked[ruiz]!["type"]!.GetValue<string>());
        }

        var draft = await world.Carla.CreateDraftAsync(Edit());
        AssertNames((await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version }))["linkedRecords"], "preview");
        var submitted = await world.Carla.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        var id = submitted.SubmissionId!.Value;
        AssertNames((await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/submissions/{id}"))["linkedRecords"], "author, pending");
        AssertNames((await world.Admin.ReviewAsync(id))["linkedRecords"], "reviewer, pending");

        // After approval the video no longer links Ana Ruiz; the stored comparison still names her from the base revision.
        await world.Admin.ApproveAsync(id, 1);
        AssertNames((await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/submissions/{id}"))["linkedRecords"], "author, decided");
        AssertNames((await world.Admin.ReviewAsync(id))["linkedRecords"], "reviewer, decided");
    }
}
