using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// Review policy behavior beyond the numbered cases: queue order, filters, saved preferences, and presence; the
/// notification center; and conflicts discovered while a submission waits for review.
/// </summary>
public sealed class ReviewWorkflowTests(PostgresFixture postgres)
{
    private static Guid[] Ids(JsonObject queue) => [.. queue["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>())];

    [Fact]
    public async Task The_queue_puts_manual_work_first_filters_saves_preferences_and_shows_presence()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var manualOld = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("a", "video", new { title = "Amber road" }));
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var timedOld = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("b", "video", new { title = "Basalt cliffs" }));
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var timedNew = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("p", "person", new { name = "Corin Vale" }));
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var manualNew = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("d", "video", new { title = "Driftwood" }));
        await world.Admin.RequireManualReviewAsync(manualNew, 1);

        // Default order: manual decisions first, then timer-eligible work, oldest first within each group.
        var queue = await maya.QueueAsync();
        Assert.Equal([manualOld, manualNew, timedOld, timedNew], Ids(queue));
        var item = queue["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == timedOld)!;
        Assert.Equal(share.Clock.GetUtcNow().AddMinutes(-10).AddHours(24), item["automaticApprovalAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal("manual_review_required", queue["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == manualNew)!["reviewReason"]!.GetValue<string>());
        Assert.Equal([manualNew, timedNew, timedOld, manualOld], Ids(await maya.QueueAsync("?sort=submitted_desc")));

        // Filters by contributor, record type, date, and manual review.
        Assert.Equal([manualOld, timedNew], Ids(await maya.QueueAsync("?contributor=carla&sort=submitted_asc")));
        Assert.Equal([timedNew], Ids(await maya.QueueAsync("?recordType=person")));
        var from = Uri.EscapeDataString(TestShare.Epoch.AddMinutes(7).ToString("O"));
        Assert.Equal([timedNew, manualNew], Ids(await maya.QueueAsync($"?submittedFrom={from}&sort=submitted_asc")));
        Assert.Equal([timedOld, timedNew], Ids(await maya.QueueAsync("?manualReview=false")));
        await maya.FailAsync(HttpMethod.Get, "/api/web/review/submissions?sort=sideways", null, HttpStatusCode.UnprocessableEntity);

        // Saved preferences apply when the request names none, per reviewer.
        using (var saved = await maya.SendAsync(HttpMethod.Put, "/api/web/review/preferences", new { sort = "submitted_desc", recordType = "video" }))
        {
            await MemberClient.Expect(saved, HttpStatusCode.OK);
        }
        Assert.Equal("video", (await maya.GetAsync<JsonObject>("/api/web/review/preferences"))["recordType"]!.GetValue<string>());
        Assert.Equal([manualNew, timedOld, manualOld], Ids(await maya.QueueAsync()));
        Assert.Equal([manualOld, manualNew, timedOld, timedNew], Ids(await world.Admin.QueueAsync()));

        // Presence: a heartbeat shows the reviewer to others, clears on leaving, inactivity, or a new revision, and
        // never affects locks or the timer.
        var due = await ReviewScenario.PendingDueAsync(share, timedOld);
        var present = await maya.PostAsync<List<MemberRefDto>>($"/api/web/review/submissions/{timedOld}/presence", new { revision = 1 });
        Assert.Equal(["maya"], present.Select(p => p.Username));
        Reviewers(await world.Admin.QueueAsync(), timedOld, ["maya"]);
        using (var left = await maya.SendAsync(HttpMethod.Delete, $"/api/web/review/submissions/{timedOld}/presence"))
        {
            Assert.True(left.IsSuccessStatusCode);
        }
        Reviewers(await world.Admin.QueueAsync(), timedOld, []);
        await maya.PostAsync<List<MemberRefDto>>($"/api/web/review/submissions/{timedOld}/presence", new { revision = 1 });
        share.Clock.Advance(TimeSpan.FromMinutes(3));
        Reviewers(await world.Admin.QueueAsync(), timedOld, []);
        await maya.PostAsync<List<MemberRefDto>>($"/api/web/review/submissions/{timedOld}/presence", new { revision = 1 });
        await world.Cleo.ReviseAsync(timedOld, 1, M2Scenario.Create("b", "video", new { title = "Basalt cliff" }));
        Reviewers(await world.Admin.QueueAsync(), timedOld, []);
        var stale = await maya.FailPostAsync($"/api/web/review/submissions/{timedOld}/presence", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal("stale_decision", stale.Code);
        Assert.NotEqual(due["submission.automatic_approval"], (await ReviewScenario.PendingDueAsync(share, timedOld))["submission.automatic_approval"]);

        // Members without the review permission see no queue.
        await world.Carla.FailAsync(HttpMethod.Get, "/api/web/review/submissions", null, HttpStatusCode.Forbidden);
    }

    private static void Reviewers(JsonObject queue, Guid id, string[] expected) =>
        Assert.Equal(expected, queue["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!["reviewers"]!.AsArray().Select(r => r!["username"]!.GetValue<string>()));

    [Fact]
    public async Task Notifications_page_count_unread_and_mark_read_for_their_owner_only()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = new List<Guid>();
        string[] titles = ["Quartz valley", "Rowan hedge", "Saffron field", "Thistle down", "Umber hills"];
        foreach (var title in titles)
        {
            var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title }));
            share.Clock.Advance(TimeSpan.FromMinutes(1));
            await world.Admin.RejectAsync(id, 1, "Out of scope for this share.");
            ids.Add(id);
        }

        // Newest first, paged with a cursor, with the unread count on each page.
        var first = await world.Carla.GetAsync<JsonObject>("/api/web/notifications?limit=2");
        Assert.Equal(5, first["unread"]!.GetValue<int>());
        var kinds = first["items"]!.AsArray().Select(n => n!["kind"]!.GetValue<string>()).Distinct();
        Assert.Equal(["submission_rejected"], kinds);
        Assert.Equal(ids[4].ToString("D"), first["items"]![0]!["subjectId"]!.GetValue<string>());
        Assert.Equal($"/contributions/submissions/{ids[4]:D}", first["items"]![0]!["link"]!.GetValue<string>());
        var seen = first["items"]!.AsArray().Select(n => n!["id"]!.GetValue<Guid>()).ToList();
        var cursor = first["nextCursor"]!.GetValue<string>();
        while (cursor is not null)
        {
            var page = await world.Carla.GetAsync<JsonObject>($"/api/web/notifications?limit=2&cursor={Uri.EscapeDataString(cursor)}");
            seen.AddRange(page["items"]!.AsArray().Select(n => n!["id"]!.GetValue<Guid>()));
            cursor = page["nextCursor"]?.GetValue<string>();
        }
        Assert.Equal(5, seen.Distinct().Count());
        // The notice names the outcome but carries no private proposal content.
        Assert.DoesNotContain("Quartz", first.ToJsonString(), StringComparison.Ordinal);

        // Marking read is per member; another member cannot mark someone else's notice.
        using (var foreign = await world.Cleo.SendAsync(HttpMethod.Post, $"/api/web/notifications/{seen[0]}/read"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        }
        using (var read = await world.Carla.SendAsync(HttpMethod.Post, $"/api/web/notifications/{seen[0]}/read"))
        {
            Assert.True(read.IsSuccessStatusCode);
        }
        Assert.Equal(4, (await world.Carla.GetAsync<JsonObject>("/api/web/notifications/unread-count"))["unread"]!.GetValue<int>());
        Assert.Equal(4, (await world.Carla.GetAsync<JsonObject>("/api/web/notifications?unread=true"))["items"]!.AsArray().Count);
        using (var all = await world.Carla.SendAsync(HttpMethod.Post, "/api/web/notifications/read-all"))
        {
            Assert.True(all.IsSuccessStatusCode);
        }
        Assert.Equal(0, (await world.Carla.GetAsync<JsonObject>("/api/web/notifications/unread-count"))["unread"]!.GetValue<int>());
        Assert.Empty((await world.Cleo.GetAsync<JsonObject>("/api/web/notifications"))["items"]!.AsArray());
        await share.NewMember().FailAsync(HttpMethod.Get, "/api/web/notifications", null, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_conflict_found_during_review_cancels_the_timer_and_tells_the_author_without_private_details()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Lantern harbour" }));
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, id));

        // Someone publishes a matching record while the submission waits: the publication rechecks open work.
        var published = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("x", "video", new { title = "Lantern harbour" }));
        Assert.Equal("pending/awaiting_review/conflict_found", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, id));

        // The author learns the cause and the next steps; reviewers see the affected record.
        // The notice names the author's own record (decision record 0028 #7) and nothing about the published match.
        var notice = Assert.Single(await world.Carla.NoticesAsync("submission_conflict", id));
        Assert.Equal("Lantern harbour", notice["recordTitle"]!.GetValue<string>());
        var withoutOwnTitle = notice.DeepClone().AsObject();
        withoutOwnTitle.Remove("recordTitle");
        Assert.DoesNotContain("Lantern", withoutOwnTitle.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(published["x"], notice.ToJsonString(), StringComparison.Ordinal);
        var own = await world.Carla.OwnAsync(id);
        var issue = own["issues"]!["issues"]!.AsArray().Single()!;
        // The published match now needs an explanation, so the stored proposal no longer validates as it stands.
        Assert.Equal(("explanation_required", "v"), (issue["code"]!.GetValue<string>(), issue["ref"]!.GetValue<string>()));
        Assert.Equal(["revise", "withdraw"], own["issues"]!["nextSteps"]!.AsArray().Select(s => s!.GetValue<string>()));
        var detail = await world.Admin.ReviewAsync(id);
        Assert.Contains(published["x"], detail["issues"]!["issues"]![0]!["recordIds"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Single(await world.Admin.NoticesAsync("review_potential_duplicates", id));

        // The timer never comes back: a revision clears the issue but the work stays with a reviewer.
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Lantern harbour'"));
        await world.Carla.ReviseAsync(id, 1, M2Scenario.Create("v", "video", new { title = "Lantern harbour at night" }, "A different film shot at the same harbour."));
        Assert.Equal("pending/awaiting_review/conflict_found", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Null((await world.Carla.OwnAsync(id))["issues"]);
        Assert.DoesNotContain("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, id));
        Assert.Empty(await world.Carla.NoticesAsync("submission_correction_reminder"));
    }
    [Fact]
    public async Task A_standalone_hash_that_takes_a_proposed_hash_flags_the_open_submission()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var existing = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("e", "video", new { title = "Granary loft" })))["e"];
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var hash = PacanidoFixture.NewUnknownOsHash();
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Signal tower" }, versions: new[] { new { oshash = hash } }));

        // Another member attaches the same file hash to a published video: the open submission can no longer publish it.
        var added = await world.Cleo.AddVersionAsync(existing, new { oshash = hash });
        Assert.Equal(HttpStatusCode.Created, added.Status);
        Assert.Equal("pending/awaiting_review/conflict_found", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, id));
        Assert.Single(await world.Carla.NoticesAsync("submission_conflict", id));
        var issues = (await world.Carla.OwnAsync(id))["issues"]!["issues"]!.AsArray();
        Assert.NotEmpty(issues);
        Assert.DoesNotContain(hash, (await world.Carla.NoticesAsync("submission_conflict", id)).Single().ToJsonString(), StringComparison.Ordinal);

        // Nothing publishes on the old timer, and approval would now fail validation.
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Signal tower'"));
        Assert.Equal("pending", (await world.Carla.OwnAsync(id))["status"]!.GetValue<string>());
    }
}
