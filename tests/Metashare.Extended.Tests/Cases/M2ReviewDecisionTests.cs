using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-13: two reviewers and a due automatic approval race against one revision and only the first valid action takes
/// effect; stale decisions fail with the latest status; viewing or commenting leaves the timer intact; Require Manual
/// Review cancels it across revisions.
/// </summary>
public sealed class M2ReviewDecisionTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-13")]
    public async Task Two_reviewers_and_a_due_approval_publish_at_most_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var outcomes = new HashSet<string>();

        string[] titles = ["Copper kettle", "Winter orchard", "Paper boats", "Night ferry"];
        foreach (var title in titles)
        {
            var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title }));
            share.Clock.Advance(TimeSpan.FromHours(24));

            var admin = world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/approve", new { revision = 1 });
            var moderator = maya.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/approve", new { revision = 1 });
            var timer = share.RunDueActionsAsync();
            await Task.WhenAll(admin, moderator, timer);

            var responses = new[] { await admin, await moderator };
            var manualWins = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
            Assert.True(manualWins <= 1);
            foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
            {
                var error = await MemberClient.ReadError(loser, HttpStatusCode.Conflict);
                Assert.Equal("stale_decision", error.Code);
                Assert.Equal("approved", error.Details!["status"].GetString());
            }
            var kind = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT decision_kind FROM submissions WHERE id = '{id}'");
            Assert.Equal(manualWins == 1 ? "manual" : "automatic", kind);
            outcomes.Add(kind!);

            // One publication: one record, one revision attributed to the submission, no locks, no live timer.
            Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM records WHERE document->>'title' = '{title}'"));
            Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM record_revisions WHERE submission_id = '{id}'"));
            Assert.Empty(await M2Scenario.LockedRecordsAsync(share, id));
            Assert.DoesNotContain(await ReviewScenario.ActionsAsync(share, id), a => a.EndsWith(":pending", StringComparison.Ordinal) && a.StartsWith("submission.", StringComparison.Ordinal));
            Assert.Single(await world.Carla.NoticesAsync("submission_approved", id));
            Assert.Equal("approved", (await world.Carla.OwnAsync(id))["status"]!.GetValue<string>());
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
        Assert.NotEmpty(outcomes);
    }

    [Fact]
    [Trait("Case", "M2-13")]
    public async Task A_rejection_a_change_request_and_a_due_approval_race_and_exactly_one_takes_effect()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var winners = new HashSet<string>();

        string[] titles = ["Salt marsh", "Signal tower", "Quiet harbour", "Iron bridge", "Glass house", "Tide pool"];
        foreach (var title in titles)
        {
            var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title }));
            share.Clock.Advance(TimeSpan.FromHours(24));

            var reject = world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/reject", new { revision = 1, reason = "Not suitable for this share." });
            var changes = maya.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/request-changes", new { revision = 1, reason = "Please add the release date." });
            var timer = share.RunDueActionsAsync();
            await Task.WhenAll(reject, changes, timer);
            using var rejected = await reject;
            using var requested = await changes;

            // Exactly one outcome: the stored state, the publication, and the author's notices agree on it.
            var state = await ReviewScenario.SubmissionStateAsync(share, id);
            var winner = state switch
            {
                _ when state.StartsWith("rejected/", StringComparison.Ordinal) => "reject",
                _ when state.StartsWith("approved/", StringComparison.Ordinal) => "approve",
                "pending/awaiting_corrections/changes_requested" => "changes",
                _ => throw new Xunit.Sdk.XunitException($"Unexpected state {state}"),
            };
            winners.Add(winner);
            Assert.Equal(winner == "reject", rejected.StatusCode == HttpStatusCode.OK);
            Assert.Equal(winner == "changes", requested.StatusCode == HttpStatusCode.OK);
            foreach (var loser in new[] { rejected, requested }.Where(r => r.StatusCode != HttpStatusCode.OK))
            {
                var error = await MemberClient.ReadError(loser, HttpStatusCode.Conflict);
                Assert.Equal(winner == "changes" ? "awaiting_corrections" : "stale_decision", error.Code);
            }

            Assert.Equal(winner == "approve" ? 1L : 0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM records WHERE document->>'title' = '{title}'"));
            Assert.Equal(winner == "approve" ? 1 : 0, (await world.Carla.NoticesAsync("submission_approved", id)).Count);
            Assert.Equal(winner == "reject" ? 1 : 0, (await world.Carla.NoticesAsync("submission_rejected", id)).Count);
            Assert.Equal(winner == "changes" ? 1 : 0, (await world.Carla.NoticesAsync("submission_changes_requested", id)).Count);
            Assert.DoesNotContain(await ReviewScenario.ActionsAsync(share, id), a => a == "submission.automatic_approval:pending");

            // A later run finds nothing left to do for this submission.
            await share.RunDueActionsAsync();
            Assert.Equal(state, await ReviewScenario.SubmissionStateAsync(share, id));
        }
        Assert.NotEmpty(winners);
    }

    [Fact]
    [Trait("Case", "M2-13")]
    public async Task Stale_decisions_fail_and_viewing_or_commenting_leaves_the_timer_intact()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Quiet harbor" }));
        var submittedAt = share.Clock.GetUtcNow();
        var due = (await ReviewScenario.PendingDueAsync(share, id))["submission.automatic_approval"];
        Assert.Equal(submittedAt.AddHours(24), due);

        // Viewing, commenting, presence, and the author's reply never touch the timer.
        share.Clock.Advance(TimeSpan.FromHours(3));
        var detail = await world.Admin.ReviewAsync(id);
        Assert.Equal(due, detail["automaticApprovalAt"]!.GetValue<DateTimeOffset>());
        Assert.False(detail["manualReview"]!.GetValue<bool>());
        await world.Admin.PostAsync<List<MemberRefDto>>($"/api/web/review/submissions/{id}/presence", new { revision = 1 });
        await world.Admin.CommentAsync(id, "Is the year right?", asReviewer: true, target: new { @ref = "v", field = "title" });
        await world.Carla.CommentAsync(id, "Yes, it is.", asReviewer: false);
        Assert.Equal(due, (await ReviewScenario.PendingDueAsync(share, id))["submission.automatic_approval"]);
        Assert.Equal(due, (await world.Admin.ReviewAsync(id))["automaticApprovalAt"]!.GetValue<DateTimeOffset>());

        // An accepted revision restarts the full waiting period and makes decisions on revision 1 stale.
        share.Clock.Advance(TimeSpan.FromHours(3));
        await world.Carla.ReviseAsync(id, 1, M2Scenario.Create("v", "video", new { title = "Quiet harbour" }));
        var restarted = share.Clock.GetUtcNow().AddHours(24);
        Assert.Equal(restarted, (await ReviewScenario.PendingDueAsync(share, id))["submission.automatic_approval"]);
        var stale = await world.Admin.FailPostAsync($"/api/web/review/submissions/{id}/approve", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal(("stale_decision", 2), (stale.Code, stale.Details!["revision"].GetInt32()));
        await world.Admin.FailPostAsync($"/api/web/review/submissions/{id}/request-changes", new { revision = 1, reason = "Old view" }, HttpStatusCode.Conflict);
        // The old revision's timer can no longer publish: its due time passes without effect.
        share.Clock.Advance(TimeSpan.FromHours(19));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));

        // A withdrawal ends it; every later decision reports the latest status.
        await world.Carla.WithdrawAsync(id);
        var withdrawn = await world.Admin.FailPostAsync($"/api/web/review/submissions/{id}/approve", new { revision = 2 }, HttpStatusCode.Conflict);
        Assert.Equal("withdrawn", withdrawn.Details!["status"].GetString());
        await world.Admin.FailPostAsync($"/api/web/review/submissions/{id}/require-manual-review", new { revision = 2 }, HttpStatusCode.Conflict);
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' LIKE 'Quiet%'"));
        Assert.Empty(await world.Carla.NoticesAsync("submission_approved"));

        // Reasons are mandatory, and an author never decides their own work.
        var other = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Second wave" }));
        var missing = await world.Admin.FailPostAsync($"/api/web/review/submissions/{other}/request-changes", new { revision = 1, reason = " " }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("reason", missing.Fields![0].Field);
        await world.Admin.FailPostAsync($"/api/web/review/submissions/{other}/reject", new { revision = 1 }, HttpStatusCode.UnprocessableEntity);
        await world.Carla.FailPostAsync($"/api/web/review/submissions/{other}/approve", new { revision = 1 }, HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Case", "M2-13")]
    public async Task Require_manual_review_cancels_the_timer_for_this_and_all_later_revisions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Stone garden" }));

        var result = await world.Admin.RequireManualReviewAsync(id, 1);
        Assert.Equal("manual_review_required", result["reviewReason"]!.GetValue<string>());
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, id));
        var queued = (await world.Admin.QueueAsync())["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;
        Assert.True(queued["manualReview"]!.GetValue<bool>());
        Assert.Equal("manual_review_required", queued["reviewReason"]!.GetValue<string>());
        Assert.Null(queued["automaticApprovalAt"]);
        // Nothing is asked of the author: the submission stays in the queue awaiting review.
        Assert.Equal("awaiting_review", (await world.Carla.OwnAsync(id))["phase"]!.GetValue<string>());

        // Later revisions and setting changes never restore the timer.
        await world.Carla.ReviseAsync(id, 1, M2Scenario.Create("v", "video", new { title = "Stone gardens" }));
        await world.Admin.UpdateSettingsAsync(new System.Text.Json.Nodes.JsonObject { ["review.automatic_approval.enabled"] = false });
        await world.Admin.EnableAutomaticApprovalAsync(1);
        await world.Carla.ReviseAsync(id, 2, M2Scenario.Create("v", "video", new { title = "Stone garden walk" }));
        Assert.DoesNotContain(await ReviewScenario.ActionsAsync(share, id), a => a == "submission.automatic_approval:pending");
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/manual_review_required", await ReviewScenario.SubmissionStateAsync(share, id));

        // Require Manual Review against a due approval: the first action to take effect decides.
        string[] titles = ["Harbour lights", "Mountain pass", "Desert wind"];
        for (var round = 1; round <= titles.Length; round++)
        {
            var title = titles[round - 1];
            var raced = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title }));
            share.Clock.Advance(TimeSpan.FromHours(1));
            var intervention = world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{raced}/require-manual-review", new { revision = 1 });
            var timer = share.RunDueActionsAsync();
            await Task.WhenAll(intervention, timer);
            using var response = await intervention;
            var published = await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM records WHERE document->>'title' = '{title}'");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                Assert.Equal(0L, published);
                Assert.Equal("pending/awaiting_review/manual_review_required", await ReviewScenario.SubmissionStateAsync(share, raced));
            }
            else
            {
                var error = await MemberClient.ReadError(response, HttpStatusCode.Conflict);
                Assert.Equal(("stale_decision", "approved"), (error.Code, error.Details!["status"].GetString()));
                Assert.Equal(1L, published);
            }
        }
    }
}
