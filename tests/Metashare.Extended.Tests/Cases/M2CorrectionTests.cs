using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-14: Request Changes with a reason, one reminder at 24 hours and closure with unlocking at 48 hours, saving keeps
/// the deadline, resubmission cancels the timers and requires manual review, new intervals affect future cases only,
/// and manual review never times out. M2-15: recovery after both deadlines closes once and sends only the closure
/// notice, leaves resolved work untouched, and creates no duplicate events when repeated.
/// </summary>
public sealed class M2CorrectionTests(PostgresFixture postgres)
{
    private static async Task<(M2World World, string VideoId)> StartAsync(TestShare share)
    {
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Lighthouse keeper" }));
        return (world, ids["v"]);
    }

    private static object EditTitle(string videoId, string title, int baseRevision = 1) =>
        M2Scenario.Edit(videoId, "video", baseRevision, new { title });

    [Fact]
    [Trait("Case", "M2-14")]
    public async Task Request_changes_reminds_once_then_closes_and_unlocks_without_publishing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, videoId) = await StartAsync(share);
        var id = await world.Carla.SubmitForReviewAsync(EditTitle(videoId, "Lighthouse keepers"));
        Assert.Equal([videoId], await M2Scenario.LockedRecordsAsync(share, id));

        var requestedAt = share.Clock.GetUtcNow();
        var result = await world.Admin.RequestChangesAsync(id, 1, "Keep the singular title and add the year.");
        Assert.Equal(("awaiting_corrections", "changes_requested"), (result["phase"]!.GetValue<string>(), result["reviewReason"]!.GetValue<string>()));

        // The author sees the reason in their view, in the thread, and in the notice.
        var own = await world.Carla.OwnAsync(id);
        Assert.Equal("Keep the singular title and add the year.", own["changesRequested"]!["reason"]!.GetValue<string>());
        Assert.Equal(requestedAt.AddHours(24), own["correctionRemindAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(requestedAt.AddHours(48), own["correctionCloseAt"]!.GetValue<DateTimeOffset>());
        var thread = await world.Carla.GetAsync<System.Text.Json.Nodes.JsonObject>($"/api/web/contributions/submissions/{id}/comments");
        var formal = Assert.Single(thread["items"]!.AsArray());
        Assert.Equal(("changes_requested", 1), (formal!["kind"]!.GetValue<string>(), formal["revision"]!.GetValue<int>()));
        Assert.Single(await world.Carla.NoticesAsync("submission_changes_requested", id));

        // Saving work, previewing a revision, and later setting changes leave the stored deadlines alone.
        var before = await ReviewScenario.PendingDueAsync(share, id);
        var saved = await world.Carla.CreateDraftAsync(EditTitle(videoId, "Lighthouse keeper (1931)"));
        await world.Carla.PreviewRevisionAsync(id, 1, EditTitle(videoId, "Lighthouse keeper (1931)"));
        (await world.Carla.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{saved.Id}")).Dispose();
        await world.Admin.SetCorrectionHoursAsync(2, 6);
        Assert.Equal(before, await ReviewScenario.PendingDueAsync(share, id));
        Assert.Equal(requestedAt.AddHours(24), before["submission.correction_reminder"]);
        Assert.Equal(requestedAt.AddHours(48), before["submission.correction_closure"]);

        // While corrections are outstanding a reviewer cannot approve or reject.
        var approve = await world.Admin.FailPostAsync($"/api/web/review/submissions/{id}/approve", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal("awaiting_corrections", approve.Code);

        // At 24 hours one reminder with the remaining time; running again sends nothing more.
        share.Clock.Advance(TimeSpan.FromHours(24));
        await share.RunDueActionsAsync();
        await share.RunDueActionsAsync();
        var reminder = Assert.Single(await world.Carla.NoticesAsync("submission_correction_reminder", id));
        Assert.Equal(24, reminder["data"]!["remainingHours"]!.GetValue<int>());
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, id));

        // At 48 hours the whole submission closes, the lock goes, and nothing is published.
        share.Clock.Advance(TimeSpan.FromHours(24));
        await share.RunDueActionsAsync();
        Assert.Equal("closed", (await world.Carla.OwnAsync(id))["status"]!.GetValue<string>());
        Assert.Equal("correction_deadline", (await world.Carla.OwnAsync(id))["closedReason"]!.GetValue<string>());
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal("Lighthouse keeper", (await world.Reader.RecordAsync(videoId))["title"]!.GetValue<string>());
        Assert.Single(await world.Carla.NoticesAsync("submission_closed", id));
        Assert.Single(await world.Carla.NoticesAsync("submission_correction_reminder", id));

        // The new intervals apply from the next request for changes.
        var next = await world.Carla.SubmitForReviewAsync(EditTitle(videoId, "The lighthouse keeper"));
        var second = share.Clock.GetUtcNow();
        await world.Admin.RequestChangesAsync(next, 1);
        var due = await ReviewScenario.PendingDueAsync(share, next);
        Assert.Equal((second.AddHours(2), second.AddHours(6)), (due["submission.correction_reminder"], due["submission.correction_closure"]));
        var order = await world.Admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new System.Text.Json.Nodes.JsonObject { ["values"] = new System.Text.Json.Nodes.JsonObject { ["review.corrections.reminder_hours"] = 8 } },
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("reminder_after_closure", order.Fields!.Single().Code);
    }

    [Fact]
    [Trait("Case", "M2-14")]
    public async Task Resubmission_cancels_the_timers_requires_manual_review_and_manual_review_never_times_out()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, videoId) = await StartAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(EditTitle(videoId, "Lighthouse keepers"));
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, id));

        // Request Changes cancels the automatic approval and starts both correction timers.
        await maya.RequestChangesAsync(id, 1, "Use the original title.");
        var actions = await ReviewScenario.ActionsAsync(share, id);
        Assert.Contains("submission.automatic_approval:cancelled", actions);
        Assert.Contains("submission.correction_reminder:pending", actions);
        Assert.Contains("submission.correction_closure:pending", actions);

        // Resubmission cancels both timers; manual approval is required from now on whatever the settings say.
        share.Clock.Advance(TimeSpan.FromHours(5));
        await world.Carla.ReviseAsync(id, 1, EditTitle(videoId, "Lighthouse keeper (original)"));
        actions = await ReviewScenario.ActionsAsync(share, id);
        // The closure cancels the reminder, or a competing runner that picked the reminder first finds it obsolete
        // because the closing deadline has passed; either way no reminder is sent.
        Assert.Contains(actions, a => a is "submission.correction_reminder:cancelled" or "submission.correction_reminder:done:obsolete");
        Assert.Contains("submission.correction_closure:cancelled", actions);
        Assert.DoesNotContain("submission.automatic_approval:pending", actions);
        var detail = await world.Admin.ReviewAsync(id);
        Assert.Equal(("awaiting_review", "changes_requested", true), (detail["phase"]!.GetValue<string>(), detail["reviewReason"]!.GetValue<string>(), detail["manualReview"]!.GetValue<bool>()));
        Assert.Equal("maya", detail["preferredReviewer"]!["username"]!.GetValue<string>());
        // The preferred reviewer gets the personal notice; the other reviewer the general one.
        Assert.Single(await maya.NoticesAsync("review_resubmitted_to_you", id));
        Assert.Empty(await maya.NoticesAsync("review_revised", id));
        Assert.Single(await world.Admin.NoticesAsync("review_revised", id));
        var queued = (await world.Admin.QueueAsync("?resubmission=true"))["items"]!.AsArray();
        Assert.Equal(id, Assert.Single(queued)!["id"]!.GetValue<Guid>());

        // Each new Request Changes starts both intervals again.
        var again = share.Clock.GetUtcNow();
        await world.Admin.RequestChangesAsync(id, 2, "Add the release year too.");
        var due = await ReviewScenario.PendingDueAsync(share, id);
        Assert.Equal((again.AddHours(24), again.AddHours(48)), (due["submission.correction_reminder"], due["submission.correction_closure"]));
        await world.Carla.ReviseAsync(id, 2, EditTitle(videoId, "Lighthouse keeper (1931)"));

        // Manual review has no deadline: weeks pass without a reminder, approval, or closure, and the lock stays.
        var notices = (await world.Carla.NoticesAsync()).Count;
        for (var week = 0; week < 8; week++)
        {
            share.Clock.Advance(TimeSpan.FromDays(7));
            await share.RunDueActionsAsync();
            await world.Admin.QueueAsync();
            await world.Carla.OwnAsync(id);
        }
        Assert.Equal("pending/awaiting_review/changes_requested", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Equal([videoId], await M2Scenario.LockedRecordsAsync(share, id));
        Assert.Equal(notices, (await world.Carla.NoticesAsync()).Count);
        await world.Admin.ApproveAsync(id, 3);
        Assert.Equal("Lighthouse keeper (1931)", (await world.Admin.RecordAsync(videoId))["title"]!.GetValue<string>());

        // A reviewer can close a submission awaiting corrections early, with a reason, and only then.
        var other = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("n", "video", new { title = "Fog signal" }));
        var early = await world.Admin.FailPostAsync($"/api/web/review/submissions/{other}/close", new { revision = 1, reason = "Too soon" }, HttpStatusCode.Conflict);
        Assert.Equal("not_awaiting_corrections", early.Code);
        await world.Admin.RequestChangesAsync(other, 1);
        await world.Admin.FailPostAsync($"/api/web/review/submissions/{other}/close", new { revision = 1 }, HttpStatusCode.UnprocessableEntity);
        await world.Admin.CloseEarlyAsync(other, 1, "The video already exists.");
        var closed = await world.Carla.OwnAsync(other);
        Assert.Equal(("closed", "reviewer_closure", "The video already exists."),
            (closed["status"]!.GetValue<string>(), closed["closedReason"]!.GetValue<string>(), closed["decision"]!["reason"]!.GetValue<string>()));
        Assert.DoesNotContain(await ReviewScenario.ActionsAsync(share, other), a => a.StartsWith("submission.", StringComparison.Ordinal) && a.EndsWith(":pending", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Case", "M2-15")]
    public async Task Recovery_after_both_deadlines_closes_once_and_sends_only_the_closure_notice()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "North pier" }),
            M2Scenario.Create("b", "video", new { title = "South pier" }),
            M2Scenario.Create("c", "video", new { title = "East pier" }));
        var overdue = await world.Carla.SubmitForReviewAsync(EditTitle(ids["a"], "North piers"));
        var resubmitted = await world.Carla.SubmitForReviewAsync(EditTitle(ids["b"], "South piers"));
        var withdrawn = await world.Carla.SubmitForReviewAsync(EditTitle(ids["c"], "East piers"));
        foreach (var id in new[] { overdue, resubmitted, withdrawn })
        {
            await world.Admin.RequestChangesAsync(id, 1);
        }
        await world.Carla.ReviseAsync(resubmitted, 1, EditTitle(ids["b"], "South pier (old)"));
        await world.Carla.WithdrawAsync(withdrawn);

        // The service is down while both deadlines pass.
        await share.RestartAsync();
        share.Clock.Advance(TimeSpan.FromHours(72));
        var carla = share.NewMember();
        await carla.SignInAsync("carla");

        // Two runners resume at once, as when a second server instance starts, and still act once per action.
        var runs = await Task.WhenAll(share.RunDueActionsAsync(), share.RunDueActionsAsync());
        Assert.True(runs.Sum() >= 1);

        // The overdue submission closes once with only the closure notice and releases its lock.
        Assert.Equal("closed/awaiting_review/changes_requested", await ReviewScenario.SubmissionStateAsync(share, overdue));
        Assert.Single(await carla.NoticesAsync("submission_closed", overdue));
        Assert.Empty(await carla.NoticesAsync("submission_correction_reminder"));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share, overdue));
        var actions = await ReviewScenario.ActionsAsync(share, overdue);
        Assert.Contains("submission.correction_closure:done:done", actions);
        // The closure cancels the reminder, or a competing runner that picked the reminder first finds it obsolete
        // because the closing deadline has passed; either way no reminder is sent.
        Assert.Contains(actions, a => a is "submission.correction_reminder:cancelled" or "submission.correction_reminder:done:obsolete");
        // Resolved work stays as it was.
        Assert.Equal("pending/awaiting_review/changes_requested", await ReviewScenario.SubmissionStateAsync(share, resubmitted));
        Assert.Equal([ids["b"]], await M2Scenario.LockedRecordsAsync(share, resubmitted));
        Assert.Equal("withdrawn", (await carla.OwnAsync(withdrawn))["closedReason"]!.GetValue<string>());
        Assert.Empty(await carla.NoticesAsync("submission_closed", withdrawn));

        // Repeating recovery, also after another restart, creates no further events.
        var events = await ReviewScenario.CountAsync(share, "SELECT count(*) FROM notifications");
        var finished = await ReviewScenario.CountAsync(share, "SELECT count(*) FROM scheduled_actions WHERE state <> 'pending'");
        Assert.Equal(0, await share.RunDueActionsAsync());
        await share.RestartAsync();
        Assert.Equal(0, await share.RunDueActionsAsync());
        Assert.Equal(events, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM notifications"));
        Assert.Equal(finished, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM scheduled_actions WHERE state <> 'pending'"));
    }
}
