using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The review sentence of M2-04: a sole Administrator can review another member's proposal and cannot approve their own
/// queued work. With direct publication for trusted roles switched off and no other Moderator or Administrator, the
/// preview warns the author, the work stays pending without a timer, and Administrators see the warning in the queue.
/// </summary>
public sealed class M2SoleAdministratorTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-04")]
    public async Task A_sole_Administrator_reviews_others_but_never_approves_their_own_queued_work()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.UpdateSettingsAsync(new JsonObject
        {
            ["contributions.direct_publication"] = false,
            ["review.automatic_approval.enabled"] = true,
        });

        // The preview tells the Administrator that their work needs another reviewer and that none exists.
        var draft = await world.Admin.CreateDraftAsync(M2Scenario.Create("a", "video", new { title = "Founders' meeting" }));
        var preview = await world.Admin.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        Assert.Equal(("manual_decision", "trusted_review_required", true),
            (preview["review"]!["route"]!.GetValue<string>(), preview["review"]!["reason"]!.GetValue<string>(), preview["review"]!["noEligibleReviewer"]!.GetValue<bool>()));
        Assert.Contains(preview["warnings"]!.AsArray(), w => w!["code"]!.GetValue<string>() == "no_eligible_reviewer");
        var submitted = await world.Admin.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        var own = submitted.SubmissionId!.Value;

        // The work stays pending without a timer, and the Administrator cannot decide it.
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, own));
        Assert.Empty(await ReviewScenario.ActionsAsync(share, own));
        var detail = await world.Admin.ReviewAsync(own);
        Assert.False(detail["canDecide"]!.GetValue<bool>());
        foreach (var action in new[] { "approve", "reject", "request-changes", "require-manual-review" })
        {
            var refused = await world.Admin.FailPostAsync($"/api/web/review/submissions/{own}/{action}", new { revision = 1, reason = "Own work" }, HttpStatusCode.Forbidden);
            Assert.Equal("own_submission", refused.Code);
        }
        var queue = await world.Admin.QueueAsync();
        Assert.Contains(queue["warnings"]!.AsArray(), w => w!["code"]!.GetValue<string>() == "no_eligible_reviewer");
        share.Clock.Advance(TimeSpan.FromDays(7));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, own));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records"));

        // The same Administrator reviews another member's proposal normally.
        var carla = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Harvest parade" }));
        Assert.True((await world.Admin.ReviewAsync(carla))["canDecide"]!.GetValue<bool>());
        await world.Admin.ApproveAsync(carla, 1);
        Assert.Equal("approved", (await world.Carla.OwnAsync(carla))["status"]!.GetValue<string>());

        // Once a Moderator exists the warning goes and the Moderator can approve the Administrator's work.
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        Assert.DoesNotContain((await world.Admin.QueueAsync())["warnings"]!.AsArray(), w => w!["code"]!.GetValue<string>() == "no_eligible_reviewer");
        await maya.ApproveAsync(own, 1);
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Founders'' meeting'"));
    }
}
