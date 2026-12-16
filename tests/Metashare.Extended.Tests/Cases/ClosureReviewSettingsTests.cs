using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Review settings applied to running timers (vision, "Contributing and reviewing": "Enabling automatic approval or
/// changing the delay applies to future submissions and revisions. Disabling it cancels pending timers immediately.
/// Re-enabling it never restarts a canceled timer for an unchanged revision. If a stricter policy requires manual
/// review, Metashare cancels any affected timers immediately." and "Metashare checks for potential duplicates again
/// before automatic publication."), and the queue's potential-duplicates filter with a saved default view
/// ("Personal review queue preferences").
/// </summary>
public sealed class ClosureReviewSettingsTests(PostgresFixture postgres)
{
    private const string Timer = "submission.automatic_approval";

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Disabling_automatic_approval_cancels_pending_timers_and_re_enabling_never_restarts_them()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var first = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Lantern market" }));
        var second = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Harbour crane" }));
        Assert.True((await ReviewScenario.PendingDueAsync(share, first)).ContainsKey(Timer));

        // Switching it off cancels every pending timer at once, before any due time.
        share.Clock.Advance(TimeSpan.FromHours(2));
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["review.automatic_approval.enabled"] = false });
        foreach (var id in new[] { first, second })
        {
            Assert.Contains($"{Timer}:cancelled", await ReviewScenario.ActionsAsync(share, id));
            Assert.DoesNotContain(Timer, (await ReviewScenario.PendingDueAsync(share, id)).Keys);
            Assert.Equal("pending/awaiting_review/automatic_approval_off", await ReviewScenario.SubmissionStateAsync(share, id));
            var queued = (await world.Admin.QueueAsync())["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;
            Assert.True(queued["manualReview"]!.GetValue<bool>());
            Assert.Null(queued["automaticApprovalAt"]);
        }

        // Switching it on again restarts nothing for the unchanged revisions: their old due time passes without effect.
        await world.Admin.EnableAutomaticApprovalAsync(24);
        Assert.Empty(await ReviewScenario.PendingDueAsync(share, first));
        Assert.Empty(await ReviewScenario.PendingDueAsync(share, second));
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/automatic_approval_off", await ReviewScenario.SubmissionStateAsync(share, first));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' IN ('Lantern market', 'Harbour crane')"));

        // New work after re-enabling gets a timer, and so does a new revision of the cancelled submission.
        var third = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Signal lamp" }));
        Assert.Equal(share.Clock.GetUtcNow().AddHours(24), (await ReviewScenario.PendingDueAsync(share, third))[Timer]);
        await world.Cleo.ReviseAsync(second, 1, M2Scenario.Create("v", "video", new { title = "Harbour cranes" }));
        Assert.Equal(share.Clock.GetUtcNow().AddHours(24), (await ReviewScenario.PendingDueAsync(share, second))[Timer]);
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_new_delay_applies_to_future_submissions_and_revisions_only()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var submittedAt = share.Clock.GetUtcNow();
        var early = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Chalk hills" }));
        var earlyDue = submittedAt.AddHours(24);

        // A longer delay keeps the running deadline and applies to the next submission.
        share.Clock.Advance(TimeSpan.FromHours(1));
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["review.automatic_approval.hours"] = 48 });
        Assert.Equal(earlyDue, (await ReviewScenario.PendingDueAsync(share, early))[Timer]);
        var laterAt = share.Clock.GetUtcNow();
        var later = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Flint coast" }));
        Assert.Equal(laterAt.AddHours(48), (await ReviewScenario.PendingDueAsync(share, later))[Timer]);

        // A shorter delay neither moves running deadlines forward nor publishes anything early.
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["review.automatic_approval.hours"] = 1 });
        Assert.Equal(earlyDue, (await ReviewScenario.PendingDueAsync(share, early))[Timer]);
        Assert.Equal(laterAt.AddHours(48), (await ReviewScenario.PendingDueAsync(share, later))[Timer]);
        share.Clock.Advance(TimeSpan.FromHours(2));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, early));

        // A revision accepted after the change starts the new delay.
        await world.Cleo.ReviseAsync(later, 1, M2Scenario.Create("v", "video", new { title = "Flint coastline" }));
        Assert.Equal(share.Clock.GetUtcNow().AddHours(1), (await ReviewScenario.PendingDueAsync(share, later))[Timer]);

        // The original deadline still publishes the early submission exactly when it was due.
        share.Clock.Advance(earlyDue - share.Clock.GetUtcNow() - TimeSpan.FromMinutes(1));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, early));
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await share.RunDueActionsAsync();
        Assert.StartsWith("approved/", await ReviewScenario.SubmissionStateAsync(share, early));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Withdrawing_the_duplicate_allowance_cancels_the_timers_of_flagged_submissions_only()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Ada Lovelace" }));
        await world.Admin.EnableAutomaticApprovalAsync(24, allowDuplicates: true);
        var flagged = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Create("p", "person", new { name = "Ada Lovelcae" }, explanation: "A different person with a similar name."));
        var plain = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("p", "person", new { name = "Mary Somerville" }));
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, flagged));
        var plainDue = (await ReviewScenario.PendingDueAsync(share, plain))[Timer];

        share.Clock.Advance(TimeSpan.FromHours(1));
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["review.automatic_approval.allow_potential_duplicates"] = false });
        Assert.Equal("pending/awaiting_review/potential_duplicates", await ReviewScenario.SubmissionStateAsync(share, flagged));
        Assert.Contains($"{Timer}:cancelled", await ReviewScenario.ActionsAsync(share, flagged));
        Assert.Equal(plainDue, (await ReviewScenario.PendingDueAsync(share, plain))[Timer]);

        // Allowing duplicates again does not restart the cancelled timer.
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["review.automatic_approval.allow_potential_duplicates"] = true });
        Assert.Empty(await ReviewScenario.PendingDueAsync(share, flagged));
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/potential_duplicates", await ReviewScenario.SubmissionStateAsync(share, flagged));
        Assert.StartsWith("approved/", await ReviewScenario.SubmissionStateAsync(share, plain));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Turning_off_direct_publication_cancels_the_timers_of_trusted_authors_only()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var promoted = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Brass band" }));
        var regular = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Tin whistle" }));

        // A promotion publishes nothing and, with direct publication on, leaves the timer running.
        using (var promotion = await world.Admin.SendAsync(HttpMethod.Put, $"/api/web/admin/members/{world.Carla.Id()}/role", new { role = "trusted_contributor" }))
        {
            await MemberClient.Expect(promotion, HttpStatusCode.OK);
        }
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, promoted));
        Assert.True((await ReviewScenario.PendingDueAsync(share, promoted)).ContainsKey(Timer));

        // Withdrawing direct publication for trusted roles requires their review, so their timer stops at once.
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["contributions.direct_publication"] = false });
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, promoted));
        Assert.Contains($"{Timer}:cancelled", await ReviewScenario.ActionsAsync(share, promoted));
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, regular));

        share.Clock.Advance(TimeSpan.FromHours(24));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Brass band'"));
        Assert.StartsWith("approved/", await ReviewScenario.SubmissionStateAsync(share, regular));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task The_automatic_approval_checks_for_potential_duplicates_again_before_publishing()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("p", "person", new { name = "Mary Somerville" }));
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));

        // A matching record goes live while another transaction holds the submission row, so the recheck of the
        // publication skips it. Only the automatic approval's own check can still catch the new duplicate.
        await using (var holder = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await holder.OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var hold = new NpgsqlCommand($"SELECT id FROM submissions WHERE id = '{id}' FOR KEY SHARE", holder, transaction))
            {
                await hold.ExecuteScalarAsync();
            }
            await world.Admin.PublishDirectlyAsync(
                M2Scenario.Create("p", "person", new { name = "Mary Somerville" }, explanation: "The mathematician, not the namesake."));
            await transaction.RollbackAsync();
        }
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));

        share.Clock.Advance(TimeSpan.FromHours(24));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/conflict_found", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'name' = 'Mary Somerville'"));
        var review = await world.Admin.ReviewAsync(id);
        Assert.True(review["manualReview"]!.GetValue<bool>());
        // The new match needs the author's explanation before anyone can approve the record.
        var issue = Assert.Single(review["issues"]!["issues"]!.AsArray())!;
        Assert.True(issue["code"]!.GetValue<string>() is "explanation_required" or "new_potential_duplicate", issue.ToJsonString());
        Assert.Single(await world.Admin.NoticesAsync("review_potential_duplicates", id));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Closure", "untested-behaviours")]
    public async Task The_queue_filters_by_potential_duplicates_and_a_saved_default_view_applies_to_its_reviewer_only()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Ada Lovelace" }));
        var flagged = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Create("p", "person", new { name = "Ada Lovelcae" }, explanation: "A different person with a similar name."));
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var plain = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("p", "person", new { name = "Mary Somerville" }));

        Assert.Equal([flagged], Ids(await maya.QueueAsync("?potentialDuplicates=true")));
        Assert.Equal([plain], Ids(await maya.QueueAsync("?potentialDuplicates=false")));
        Assert.Equal([flagged, plain], Ids(await maya.QueueAsync()));

        // "Save as my default view" stores the filter; later visits without filters apply it, for this reviewer only.
        var saved = await maya.PutAsync<JsonObject>("/api/web/review/preferences", new { potentialDuplicates = true });
        Assert.True(saved["potentialDuplicates"]!.GetValue<bool>());
        Assert.True((await maya.GetAsync<JsonObject>("/api/web/review/preferences"))["potentialDuplicates"]!.GetValue<bool>());
        var queue = await maya.QueueAsync();
        Assert.Equal([flagged], Ids(queue));
        Assert.True(queue["applied"]!["potentialDuplicates"]!.GetValue<bool>());
        Assert.Equal([flagged, plain], Ids(await world.Admin.QueueAsync()));
        // An explicit filter still overrides the saved view for one request.
        Assert.Equal([plain], Ids(await maya.QueueAsync("?potentialDuplicates=false")));
    }

    private static Guid[] Ids(JsonObject queue) => [.. queue["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>())];
}
