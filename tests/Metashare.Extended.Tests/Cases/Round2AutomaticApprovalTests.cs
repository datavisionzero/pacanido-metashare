using Metashare.Extended.Tests.Infrastructure;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The automatic approval checks for potential duplicates itself before publishing (vision: "Metashare checks for
/// potential duplicates again before automatic publication"). The closure's test let the deferred recheck of the
/// publication run first, so it stayed green without the handler's own check (reconciliation, closure items that did
/// not hold, row 1). Here the deferred recheck is still waiting when the timer fires.
/// </summary>
public sealed class Round2AutomaticApprovalTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-12")]
    public async Task The_automatic_approval_finds_a_new_duplicate_itself_while_the_deferred_recheck_still_waits()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("p", "person", new { name = "Mary Somerville" }));
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));

        // A matching record goes live while another transaction holds the submission row, so the publication's inline
        // recheck skips it and defers it.
        await using (var holder = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await holder.OpenAsync(TestContext.Current.CancellationToken);
            await using var transaction = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using (var hold = new NpgsqlCommand($"SELECT id FROM submissions WHERE id = '{id}' FOR KEY SHARE", holder, transaction))
            {
                await hold.ExecuteScalarAsync(TestContext.Current.CancellationToken);
            }
            await world.Admin.PublishDirectlyAsync(
                M2Scenario.Create("p", "person", new { name = "Mary Somerville" }, explanation: "The mathematician, not the namesake."));
            await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        }
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));

        // The deferred recheck has not run yet when the timer fires: only the approval's own check stands between the
        // new duplicate and publication.
        Assert.Equal(1L, await ReviewScenario.CountAsync(share,
            $"SELECT count(*) FROM scheduled_actions WHERE kind = 'submission.recheck' AND subject_id = '{id}' AND state = 'pending'"));
        await M2Scenario.ExecuteAsync(share.Database,
            $"UPDATE scheduled_actions SET due_at = due_at + interval '30 days' WHERE kind = 'submission.recheck' AND subject_id = '{id}' AND state = 'pending'");

        share.Clock.Advance(TimeSpan.FromHours(24));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/conflict_found", await ReviewScenario.SubmissionStateAsync(share, id));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'name' = 'Mary Somerville'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share,
            $"SELECT count(*) FROM scheduled_actions WHERE kind = 'submission.recheck' AND subject_id = '{id}' AND state = 'pending'"));
        var review = await world.Admin.ReviewAsync(id);
        Assert.True(review["manualReview"]!.GetValue<bool>());
        Assert.Single(await world.Admin.NoticesAsync("review_potential_duplicates", id));
    }
}
