using System.Net;
using Metashare.Core.Members;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Members;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The submission side of M2-06, driven through the account lifecycle handlers the membership feature calls inside its
/// transaction: suspension closes open work and releases its locks by default, or keeps it for manual review with its
/// correction deadlines; demotion to Reader closes open catalog work with a notice; promotion never publishes queued
/// work; a deletion request closes open work and final deletion removes private work and detaches comments.
/// </summary>
public sealed class M2AccountEventTests(PostgresFixture postgres)
{
    private static async Task<(M2World World, Dictionary<string, string> Ids)> StartAsync(TestShare share)
    {
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Clockwork owl" }),
            M2Scenario.Create("b", "video", new { title = "Velvet curtain" }));
        await world.Admin.EnableAutomaticApprovalAsync(24);
        return (world, ids);
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Suspension_closes_open_work_and_releases_locks_by_default()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartAsync(share);
        var waiting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var correcting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(correcting, 1);
        var bystander = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Paper lantern" }));

        await ReviewScenario.RunLifecycleAsync(share, null, h => h.OnSuspendedAsync(world.Carla.Id(), SuspensionWorkPolicy.CloseOpenSubmissions, default));

        foreach (var id in new[] { waiting, correcting })
        {
            Assert.StartsWith("closed/", await ReviewScenario.SubmissionStateAsync(share, id));
            Assert.Equal("suspension", (await world.Carla.OwnAsync(id))["closedReason"]!.GetValue<string>());
            Assert.Single(await world.Carla.NoticesAsync("submission_closed", id));
            Assert.DoesNotContain(await ReviewScenario.ActionsAsync(share, id), a => a.StartsWith("submission.", StringComparison.Ordinal) && a.EndsWith(":pending", StringComparison.Ordinal));
        }
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal(["submission.automatic_approval:pending"], await ReviewScenario.ActionsAsync(share, bystander));

        // Nothing of the suspended author's publishes later; the records are free for others again.
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        Assert.Equal("Velvet curtain", (await world.Admin.RecordAsync(ids["b"]))["title"]!.GetValue<string>());
        Assert.Equal("approved", (await world.Cleo.OwnAsync(bystander))["status"]!.GetValue<string>());
        await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "The clockwork owl" }));
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Suspension_can_keep_work_for_manual_review_with_its_correction_deadlines()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartAsync(share);
        var waiting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var correcting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(correcting, 1);
        var deadlines = await ReviewScenario.PendingDueAsync(share, correcting);

        await ReviewScenario.RunLifecycleAsync(share, null, h => h.OnSuspendedAsync(world.Carla.Id(), SuspensionWorkPolicy.KeepForManualReview, default));

        // The waiting submission keeps its lock and stays in the queue, but its automatic approval is gone for good.
        Assert.Equal("pending/awaiting_review/author_suspended", await ReviewScenario.SubmissionStateAsync(share, waiting));
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, waiting));
        var queued = (await world.Admin.QueueAsync())["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == waiting)!;
        Assert.True(queued["manualReview"]!.GetValue<bool>());
        // The submission awaiting corrections keeps both deadlines unchanged.
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, correcting));
        Assert.Equal(deadlines, await ReviewScenario.PendingDueAsync(share, correcting));
        Assert.Equal(new[] { ids["a"], ids["b"] }.Order(StringComparer.Ordinal), (await M2Scenario.LockedRecordsAsync(share)).Order(StringComparer.Ordinal));
        Assert.Empty(await world.Carla.NoticesAsync("submission_closed"));

        // After the suspension ends nothing publishes on its own: the deadlines run as stored, approval stays manual.
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/author_suspended", await ReviewScenario.SubmissionStateAsync(share, waiting));
        Assert.Equal("correction_deadline", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM submissions WHERE id = '{correcting}'"));
        await world.Admin.ApproveAsync(waiting, 1);
        Assert.Equal("Clockwork owls", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Demotion_to_Reader_closes_open_work_and_promotion_never_publishes_queued_work()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartAsync(share);

        // Promotion: the queued work stays queued and keeps its timer; nothing publishes at the moment of promotion.
        var queued = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var corrected = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(corrected, 1);
        await ReviewScenario.RunLifecycleAsync(share, ReviewScenario.SetRole(world.Carla.Id(), "trusted_contributor"),
            h => h.OnRoleChangedAsync(world.Carla.Id(), Role.Contributor, Role.TrustedContributor, default));
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, queued));
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, corrected));
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        // Promotion does not bypass the request for changes: the revision still needs a Moderator or Administrator.
        await world.Carla.ReviseAsync(corrected, 1, M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtain (1952)" }));
        Assert.Equal("pending/awaiting_review/changes_requested", await ReviewScenario.SubmissionStateAsync(share, corrected));

        // A stricter policy for trusted roles cancels the timer at once instead of publishing.
        await world.Admin.UpdateSettingsAsync(new System.Text.Json.Nodes.JsonObject { ["contributions.direct_publication"] = false });
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, queued));
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, queued));

        // Demotion to Reader closes all open catalog work with a notice and releases its locks.
        await ReviewScenario.RunLifecycleAsync(share, ReviewScenario.SetRole(world.Carla.Id(), "reader"),
            h => h.OnRoleChangedAsync(world.Carla.Id(), Role.TrustedContributor, Role.Reader, default));
        foreach (var id in new[] { queued, corrected })
        {
            Assert.Equal("demotion", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM submissions WHERE id = '{id}'"));
            Assert.Single(await world.Carla.NoticesAsync("submission_closed", id));
        }
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        Assert.Equal("Velvet curtain", (await world.Admin.RecordAsync(ids["b"]))["title"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Deletion_request_closes_open_work_and_final_deletion_removes_private_work()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await world.Admin.UpdateSettingsAsync(new System.Text.Json.Nodes.JsonObject { ["review.automatic_approval.enabled"] = false });
        var published = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("p", "video", new { title = "Marble staircase" }));
        await world.Admin.ApproveAsync(published, 1);
        var open = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var rejected = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("r", "video", new { title = "Tin soldier" }));
        await world.Admin.RejectAsync(rejected, 1);
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("d", "video", new { title = "Glass harbor" }));
        // Maya comments on Cleo's work; her account is deleted later.
        var cleos = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Paper lantern" }));
        await maya.CommentAsync(cleos, "Which year is this from?", asReviewer: true);

        // A deletion request closes the open work and releases the lock.
        await ReviewScenario.RunLifecycleAsync(share, null, h => h.OnDeletionRequestedAsync(world.Carla.Id(), default));
        Assert.Equal("account_deletion", (await world.Carla.OwnAsync(open))["closedReason"]!.GetValue<string>());
        Assert.Single(await world.Carla.NoticesAsync("submission_closed", open));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));

        // Final deletion removes drafts, unsuccessful submissions, and the member's notices; published work stays.
        await ReviewScenario.RunLifecycleAsync(share, null, h => h.OnDeletedAsync(world.Carla.Id(), default));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM drafts WHERE id = '{draft.Id}'"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id IN ('{open}', '{rejected}')"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM notifications WHERE member_id = '{world.Carla.Id()}'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{published}' AND status = 'approved'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Marble staircase'"));

        await ReviewScenario.RunLifecycleAsync(share, null, h => h.OnDeletedAsync(maya.Id(), default));
        var thread = await world.Cleo.GetAsync<System.Text.Json.Nodes.JsonObject>($"/api/web/contributions/submissions/{cleos}/comments");
        var comment = Assert.Single(thread["items"]!.AsArray())!;
        Assert.Equal("Deleted User", comment["author"]!["username"]!.GetValue<string>());
        Assert.Equal("Which year is this from?", comment["body"]!.GetValue<string>());
        Assert.Equal("pending", (await world.Cleo.OwnAsync(cleos))["status"]!.GetValue<string>());
        await world.Admin.FailAsync(HttpMethod.Get, $"/api/web/review/submissions/{open}", null, HttpStatusCode.NotFound);
    }
}
