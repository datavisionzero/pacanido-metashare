using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-16: drafts and unsuccessful submissions are kept for 30 days with one reminder seven days before deletion; reuse
/// after rejection or closure needs a new manual decision; open reviews and requested corrections survive cleanup.
/// </summary>
public sealed class M2RetentionTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-16")]
    public async Task Drafts_are_deleted_30_days_after_the_last_content_change_with_one_reminder()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var start = share.Clock.GetUtcNow();
        var kept = await world.Carla.CreateDraftAsync(M2Scenario.Create("k", "video", new { title = "Tidal clock" }));
        var idle = await world.Carla.CreateDraftAsync(M2Scenario.Create("i", "video", new { title = "Salt marsh" }));
        Assert.Equal(start.AddDays(30), idle.ExpiresAt);
        var due = await ReviewScenario.PendingDueAsync(share, idle.Id);
        Assert.Equal((start.AddDays(23), start.AddDays(30)), (due["retention.draft_reminder"], due["retention.draft_delete"]));

        // A content change on day 10 restarts the 30 days and replaces both timers.
        await AdvanceAsync(share, 10, world.Carla);
        var changed = await UpdateDraftAsync(world.Carla, kept, M2Scenario.Create("k", "video", new { title = "Tidal clocks" }));
        var changedAt = share.Clock.GetUtcNow();
        Assert.Equal(changedAt.AddDays(30), changed.ExpiresAt);
        due = await ReviewScenario.PendingDueAsync(share, kept.Id);
        Assert.Equal((changedAt.AddDays(23), changedAt.AddDays(30)), (due["retention.draft_reminder"], due["retention.draft_delete"]));
        Assert.Contains("retention.draft_delete:cancelled", await ReviewScenario.ActionsAsync(share, kept.Id));

        // Day 23: one reminder for the untouched draft only.
        await AdvanceAsync(share, 13, world.Carla);
        var reminder = Assert.Single(await world.Carla.NoticesAsync("draft_deletion_reminder"));
        Assert.Equal(idle.Id.ToString("D"), reminder["subjectId"]!.GetValue<string>());
        Assert.Equal(start.AddDays(30), reminder["data"]!["deleteAt"]!.GetValue<DateTimeOffset>());

        // Day 30: the draft has expired for reading before cleanup runs, then cleanup removes it.
        share.Clock.Advance(TimeSpan.FromDays(7));
        await world.Carla.FailAsync(HttpMethod.Get, $"/api/web/contributions/drafts/{idle.Id}", null, HttpStatusCode.NotFound);
        Assert.DoesNotContain((await world.Carla.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items, d => d.Id == idle.Id);
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM drafts WHERE id = '{idle.Id}'"));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM drafts WHERE id = '{idle.Id}'"));
        Assert.Single(await world.Carla.NoticesAsync("draft_deletion_reminder"));

        // The changed draft follows its own later schedule: reminder on day 33, deletion on day 40.
        await AdvanceAsync(share, 3, world.Carla);
        Assert.Equal(2, (await world.Carla.NoticesAsync("draft_deletion_reminder")).Count);
        Assert.Equal("Tidal clocks", (await world.Carla.GetAsync<DraftDto>($"/api/web/contributions/drafts/{kept.Id}")).Items[0].Document["title"]!.GetValue<string>());
        await AdvanceAsync(share, 7, world.Carla);
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM drafts"));
        Assert.Equal(2, (await world.Carla.NoticesAsync("draft_deletion_reminder")).Count);
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM scheduled_actions WHERE kind LIKE 'retention.draft%' AND state = 'pending'"));
    }

    [Fact]
    [Trait("Case", "M2-16")]
    public async Task Unsuccessful_submissions_expire_reuse_needs_a_manual_decision_and_open_work_survives()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Granite quarry" }));
        var video = ids["v"];

        var rejected = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 1, new { title = "Granite quarries" }));
        var closed = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Ferry timetable" }));
        var withdrawn = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("w", "video", new { title = "Signal box" }));
        var open = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("o", "video", new { title = "Lantern festival" }));
        var corrections = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("r", "video", new { title = "Windmill sails" }));

        // The closed one runs out of correction time at 48 hours; the other request for changes has a long deadline.
        await world.Admin.RequestChangesAsync(closed, 1);
        await world.Admin.SetCorrectionHoursAsync(8000, 8760);
        await world.Admin.RequestChangesAsync(corrections, 1);
        await world.Admin.CommentAsync(rejected, "The plural is not used anywhere.", asReviewer: true, target: new { @ref = video, field = "title" });
        await world.Admin.RejectAsync(rejected, 1, "Keep the published title.");
        await world.Carla.WithdrawAsync(withdrawn);
        var rejectedAt = share.Clock.GetUtcNow();
        Assert.Equal(rejectedAt.AddDays(30), (await world.Carla.OwnAsync(rejected))["retainedUntil"]!.GetValue<DateTimeOffset>());
        await AdvanceAsync(share, 2, world.Carla, world.Cleo, world.Admin);
        Assert.Equal("closed", (await world.Carla.OwnAsync(closed))["status"]!.GetValue<string>());
        var closedAt = rejectedAt.AddDays(2);

        // Reuse after rejection and after closure: the copies validate and lock again and need a manual decision, even
        // with automatic approval switched on, while a fresh submission gets the timer.
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var fromRejected = await SubmitCopyAsync(world.Carla, rejected);
        var fromClosed = await SubmitCopyAsync(world.Carla, closed);
        var fresh = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("f", "video", new { title = "Brass band" }));
        foreach (var copy in new[] { fromRejected, fromClosed })
        {
            var detail = await world.Admin.ReviewAsync(copy);
            Assert.Equal(("resubmitted_work", true), (detail["reviewReason"]!.GetValue<string>(), detail["manualReview"]!.GetValue<bool>()));
            Assert.Null(detail["automaticApprovalAt"]);
            Assert.DoesNotContain(await ReviewScenario.ActionsAsync(share, copy), a => a.StartsWith("submission.automatic_approval", StringComparison.Ordinal));
        }
        Assert.Equal([video], await M2Scenario.LockedRecordsAsync(share, fromRejected));
        Assert.Equal("automatic_approval", (await world.Admin.ReviewAsync(fresh))["reviewReason"]!.GetValue<string>());
        // Open or approved work cannot be copied.
        var notReusable = await world.Cleo.FailPostAsync($"/api/web/contributions/submissions/{open}/copy", new { }, HttpStatusCode.Conflict);
        Assert.Equal("submission_not_reusable", notReusable.Code);
        // The original keeps its decision and its feedback while retained.
        Assert.Equal("rejected", (await world.Carla.OwnAsync(rejected))["status"]!.GetValue<string>());

        // Seven days before deletion: one reminder for each unsuccessful submission.
        await AdvanceAsync(share, 21, world.Carla, world.Cleo, world.Admin);
        Assert.Single(await world.Carla.NoticesAsync("submission_deletion_reminder", rejected));
        Assert.Single(await world.Carla.NoticesAsync("submission_deletion_reminder", withdrawn));
        Assert.Empty(await world.Carla.NoticesAsync("submission_deletion_reminder", closed));
        await AdvanceAsync(share, 2, world.Carla, world.Cleo, world.Admin);
        Assert.Single(await world.Carla.NoticesAsync("submission_deletion_reminder", closed));
        Assert.Single(await world.Carla.NoticesAsync("submission_deletion_reminder", rejected));

        // Day 30 after the rejection: expired for reading before cleanup, then removed with revisions and feedback.
        share.Clock.Advance(rejectedAt.AddDays(30) - share.Clock.GetUtcNow());
        await world.Carla.FailAsync(HttpMethod.Get, $"/api/web/contributions/submissions/{rejected}", null, HttpStatusCode.NotFound);
        Assert.DoesNotContain((await world.Carla.GetAsync<SubmissionListDto>("/api/web/contributions/submissions")).Items, s => s.Id == rejected);
        await world.Carla.FailPostAsync($"/api/web/contributions/submissions/{rejected}/copy", new { }, HttpStatusCode.NotFound);
        await share.RunDueActionsAsync();
        foreach (var gone in new[] { rejected, withdrawn })
        {
            Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{gone}'"));
            Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submission_revisions WHERE submission_id = '{gone}'"));
            Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submission_comments WHERE submission_id = '{gone}'"));
            Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM notifications WHERE subject_id = '{gone:D}'"));
        }
        // The copy made from it stays, still locked and still waiting for a reviewer.
        Assert.Equal("pending/awaiting_review/resubmitted_work", await ReviewScenario.SubmissionStateAsync(share, fromRejected));
        Assert.Equal([video], await M2Scenario.LockedRecordsAsync(share, fromRejected));
        share.Clock.Advance(closedAt.AddDays(30) - share.Clock.GetUtcNow());
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{closed}'"));

        // Open reviews and requested corrections survive routine cleanup for as long as they stay open.
        await AdvanceAsync(share, 30, world.Carla, world.Cleo, world.Admin);
        Assert.StartsWith("pending/awaiting_review/", await ReviewScenario.SubmissionStateAsync(share, open));
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, corrections));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submission_names WHERE submission_id = '{open}'"));
        Assert.Equal("pending/awaiting_review/resubmitted_work", await ReviewScenario.SubmissionStateAsync(share, fromClosed));
        Assert.Empty(await world.Cleo.NoticesAsync("submission_deletion_reminder"));
        await world.Admin.ApproveAsync(fromRejected, 1);
        Assert.Equal("Granite quarries", (await world.Admin.RecordAsync(video))["title"]!.GetValue<string>());
    }

    private static async Task<DraftDto> UpdateDraftAsync(MemberClient member, DraftDto draft, params object[] items)
    {
        using var response = await member.SendAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}", new { version = draft.Version, items });
        return await MemberClient.Read<DraftDto>(response);
    }

    private static async Task<Guid> SubmitCopyAsync(MemberClient author, Guid submissionId)
    {
        var draft = await M2Scenario.ReadCreatedAsync<DraftDto>(
            await author.SendAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{submissionId}/copy", new { }));
        var json = await author.JsonAsync($"/api/web/contributions/drafts/{draft.Id}");
        Assert.Equal(submissionId, json["sourceSubmissionId"]!.GetValue<Guid>());
        var result = await author.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", result.Outcome);
        return result.SubmissionId!.Value;
    }

    /// <summary>Moves the clock forward a day at a time, running due actions and keeping the members' sessions active.</summary>
    private static async Task AdvanceAsync(TestShare share, int days, params MemberClient[] members)
    {
        for (var day = 0; day < days; day++)
        {
            share.Clock.Advance(TimeSpan.FromDays(1));
            await share.RunDueActionsAsync();
            foreach (var member in members)
            {
                await member.GetAsync<JsonObject>("/api/web/notifications/unread-count");
            }
        }
    }
}
