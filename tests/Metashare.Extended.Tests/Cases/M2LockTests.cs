using System.Net;
using System.Net.Http.Json;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-10: an open submission locks exactly the records it edits, all at once or not at all. Referencing a record
/// leaves it editable, a revision moves the locks, and every way out of the open state (withdrawal, rejection,
/// approval, closure) releases them. Standalone file versions still go live on a locked video.
/// </summary>
public sealed class M2LockTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-10")]
    public async Task Racing_proposals_over_overlapping_records_give_the_winner_every_lock_and_the_loser_none()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Signal study" }),
            M2Scenario.Create("v2", "video", new { title = "Relay notes" }),
            M2Scenario.Create("v3", "video", new { title = "Beacon" }));

        for (var round = 1; round <= 3; round++)
        {
            var revision = round;
            var carlaDraft = await world.Carla.CreateDraftAsync(
                M2Scenario.Edit(ids["v1"], "video", revision, new { title = $"Signal study {round}" }),
                M2Scenario.Edit(ids["v2"], "video", revision, new { title = $"Relay notes (Carla {round})" }));
            var cleoDraft = await world.Cleo.CreateDraftAsync(
                M2Scenario.Edit(ids["v2"], "video", revision, new { title = $"Relay notes (Cleo {round})" }),
                M2Scenario.Edit(ids["v3"], "video", revision, new { title = $"Beacon {round}" }));
            var carlaPreview = await world.Carla.PreviewAsync(carlaDraft);
            var cleoPreview = await world.Cleo.PreviewAsync(cleoDraft);

            var responses = await Task.WhenAll(
                world.Carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{carlaDraft.Id}/submit", new { version = 1, previewToken = carlaPreview.PreviewToken }),
                world.Cleo.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{cleoDraft.Id}/submit", new { version = 1, previewToken = cleoPreview.PreviewToken }));
            var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            var loser = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            var submissionId = (await winner.Content.ReadFromJsonAsync<SubmitResultDto>(MemberClient.Json))!.SubmissionId!.Value;
            var error = await MemberClient.ReadError(loser, HttpStatusCode.Conflict);
            Assert.Equal("records_locked", error.Code);
            Assert.Equal([ids["v2"]], error.Details!["recordIds"].EnumerateArray().Select(e => e.GetString()));
            Assert.DoesNotContain(submissionId.ToString(), error.Message, StringComparison.OrdinalIgnoreCase);

            // The winner holds every lock it needs; the loser holds none, has no submission, and keeps its draft.
            var winnerIsCarla = winner == responses[0];
            var expected = winnerIsCarla ? new[] { ids["v1"], ids["v2"] } : [ids["v2"], ids["v3"]];
            Assert.Equal(expected.Order(StringComparer.Ordinal), await M2Scenario.LockedRecordsAsync(share));
            Assert.Equal(expected.Order(StringComparer.Ordinal), await M2Scenario.LockedRecordsAsync(share, submissionId));
            Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));
            var loserClient = winnerIsCarla ? world.Cleo : world.Carla;
            Assert.Single((await loserClient.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);
            foreach (var response in responses)
            {
                response.Dispose();
            }

            // Clean up for the next round: approve the winner and discard the loser's draft.
            await world.Admin.ApproveAsync(submissionId, 1);
            await MemberClient.Expect(await loserClient.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{(winnerIsCarla ? cleoDraft : carlaDraft).Id}"), HttpStatusCode.NoContent);
            Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
            // Bring every video to the same revision for the next round.
            var detail = new Dictionary<string, int>();
            foreach (var key in new[] { "v1", "v2", "v3" })
            {
                detail[key] = (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{ids[key]}")).Revision;
            }
            foreach (var key in detail.Where(d => d.Value == round).Select(d => d.Key))
            {
                await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(ids[key], "video", round, new { title = $"{key} after round {round}" }));
            }
        }
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M2-10")]
    public async Task Referencing_a_record_leaves_it_editable_and_a_locked_record_stays_linkable_without_disclosing_the_holder()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("video", "video", new { title = "Signal study" }),
            M2Scenario.Create("person", "person", new { name = "Ada Lovelace" }),
            M2Scenario.Create("studio", "studio", new { name = "Signal Works" }));

        // Carla edits the video and the studio, and links the person to the video.
        var carla = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Edit(ids["video"], "video", 1, new { title = "Signal study", credits = new[] { new { personId = ids["person"], role = "Actor" } } }),
            M2Scenario.Edit(ids["studio"], "studio", 1, new { name = "Signal Works", description = "Night recordings" }));
        Assert.Equal(new[] { ids["studio"], ids["video"] }.Order(StringComparer.Ordinal), await M2Scenario.LockedRecordsAsync(share, carla));

        // The linked person is not locked: Cleo edits it, and links the locked studio from a new video.
        var cleo = await world.Cleo.SubmitForReviewAsync(
            M2Scenario.Edit(ids["person"], "person", 1, new { name = "Ada Lovelace", description = "Mathematician" }),
            M2Scenario.Create("new-1", "video", new { title = "Relay notes", studioIds = new[] { ids["studio"] } }));
        Assert.Equal([ids["person"]], await M2Scenario.LockedRecordsAsync(share, cleo));

        // Editing a locked record is refused in the preview without naming the other submission or its author.
        var draft = await world.Cleo.CreateDraftAsync(M2Scenario.Edit(ids["studio"], "studio", 1, new { name = "Signal Works", description = "Day recordings" }));
        var preview = await world.Cleo.PreviewAsync(draft);
        var issue = Assert.Single(preview.Errors);
        Assert.Equal((ids["studio"], "record_locked"), (issue.Ref, issue.Code));
        Assert.DoesNotContain("carla", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(carla.ToString(), issue.Message, StringComparison.OrdinalIgnoreCase);
        var locked = await M2Scenario.ExpectErrorAsync(await world.Cleo.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = 1, previewToken = "none" }), HttpStatusCode.Conflict);
        Assert.Equal("preview_outdated", locked.Code);
        var record = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{ids["studio"]}");
        Assert.NotNull(record.Lock);
        Assert.DoesNotContain(carla.ToString(), System.Text.Json.JsonSerializer.Serialize(record, MemberClient.Json), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Case", "M2-10")]
    public async Task Withdrawal_rejection_approval_and_closure_each_release_every_lock()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Signal study" }),
            M2Scenario.Create("v2", "video", new { title = "Relay notes" }));
        object[] Edits(int revision, string suffix) =>
        [
            M2Scenario.Edit(ids["v1"], "video", revision, new { title = $"Signal study {suffix}" }),
            M2Scenario.Edit(ids["v2"], "video", revision, new { title = $"Relay notes {suffix}" }),
        ];
        var all = new[] { ids["v1"], ids["v2"] }.Order(StringComparer.Ordinal).ToArray();

        // Withdrawal releases the locks, keeps the catalog unchanged, and keeps the work for the author.
        var withdrawn = await world.Carla.SubmitForReviewAsync(Edits(1, "(withdrawn)"));
        Assert.Equal(all, await M2Scenario.LockedRecordsAsync(share));
        var item = await world.Carla.WithdrawAsync(withdrawn);
        Assert.Equal(("withdrawn", "withdrawn"), (item["status"]!.GetValue<string>(), item["closedReason"]!.GetValue<string>()));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal("Signal study", (await world.Reader.RecordAsync(ids["v1"]))["title"]!.GetValue<string>());
        var kept = await world.Carla.JsonAsync($"/api/web/contributions/submissions/{withdrawn}");
        Assert.Equal("Signal study (withdrawn)", kept["items"]!.AsArray()[0]!["document"]!["title"]!.GetValue<string>());
        Assert.Equal("submission_not_open", (await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{withdrawn}/withdraw", new { }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("submission_not_found", (await world.Cleo.FailAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{withdrawn}/withdraw", new { }, HttpStatusCode.NotFound)).Code);
        Assert.Empty((await world.Admin.GetAsync<QueueDto>("/api/web/review/submissions")).Items);

        // Rejection releases them.
        var rejected = await world.Carla.SubmitForReviewAsync(Edits(1, "(rejected)"));
        Assert.Equal(all, await M2Scenario.LockedRecordsAsync(share));
        await world.Admin.RejectAsync(rejected, 1);
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));

        // Closure through the single internal operation releases them and cancels the submission's scheduled actions.
        var closed = await world.Carla.SubmitForReviewAsync(Edits(1, "(closed)"));
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO scheduled_actions (kind, subject_id, due_at, created_at) VALUES ('submission.reminder', '{closed:D}', now() + interval '1 day', now());
            INSERT INTO scheduled_actions (kind, subject_id, due_at, created_at) VALUES ('other.action', '{closed:D}', now() + interval '1 day', now());
            """);
        await using (var scope = share.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
            var closer = scope.ServiceProvider.GetRequiredService<SubmissionCloser>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.True(await closer.CloseAsync(closed, SubmissionStatuses.Closed, CloseReasons.Suspension, null, null, CancellationToken.None));
            Assert.False(await closer.CloseAsync(closed, SubmissionStatuses.Closed, CloseReasons.Suspension, null, null, CancellationToken.None));
            await transaction.CommitAsync();
        }
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal("cancelled", await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT state FROM scheduled_actions WHERE kind = 'submission.reminder'"));
        Assert.Equal("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT state FROM scheduled_actions WHERE kind = 'other.action'"));
        var closedView = await world.Carla.JsonAsync($"/api/web/contributions/submissions/{closed}");
        Assert.Equal(("closed", "suspension"), (closedView["status"]!.GetValue<string>(), closedView["closedReason"]!.GetValue<string>()));

        // Approval releases them after publishing.
        var approved = await world.Carla.SubmitForReviewAsync(Edits(1, "(approved)"));
        await world.Admin.ApproveAsync(approved, 1);
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal("Relay notes (approved)", (await world.Reader.RecordAsync(ids["v2"]))["title"]!.GetValue<string>());
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submission_names"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M2-10")]
    public async Task A_revision_moves_the_locks_racing_revisions_produce_one_revision_and_standalone_versions_still_go_live()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Signal study" }),
            M2Scenario.Create("v2", "video", new { title = "Relay notes" }),
            M2Scenario.Create("v3", "video", new { title = "Beacon" }));

        var submission = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["v1"], "video", 1, new { title = "Signal study (cut)" }));
        Assert.Equal([ids["v1"]], await M2Scenario.LockedRecordsAsync(share, submission));

        // Revision 2 edits v2 instead of v1: the locks follow, and v1 is free for Cleo.
        var revised = await world.Carla.ReviseAsync(submission, 1, M2Scenario.Edit(ids["v2"], "video", 1, new { title = "Relay notes (cut)" }));
        Assert.Equal(("revised", 2), (revised["outcome"]!.GetValue<string>(), revised["revision"]!.GetValue<int>()));
        Assert.Equal([ids["v2"]], await M2Scenario.LockedRecordsAsync(share, submission));
        var cleo = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["v1"], "video", 1, new { title = "Signal study (Cleo)" }), M2Scenario.Edit(ids["v3"], "video", 1, new { title = "Beacon (Cleo)" }));

        // A revision that needs a record locked elsewhere is refused and changes nothing.
        var blocked = await world.Carla.PreviewRevisionAsync(submission, 2,
            M2Scenario.Edit(ids["v2"], "video", 1, new { title = "Relay notes (cut)" }), M2Scenario.Edit(ids["v3"], "video", 1, new { title = "Beacon (Carla)" }));
        Assert.Contains(blocked["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "record_locked" && e["ref"]!.GetValue<string>() == ids["v3"]);
        Assert.Equal([ids["v2"]], await M2Scenario.LockedRecordsAsync(share, submission));
        Assert.Equal(2, (await world.Carla.JsonAsync($"/api/web/contributions/submissions/{submission}"))["revision"]!.GetValue<int>());

        // Two revisions race from revision 2: exactly one becomes revision 3, the other is stale.
        object[] first = [M2Scenario.Edit(ids["v2"], "video", 1, new { title = "Relay notes (tab one)" })];
        object[] second = [M2Scenario.Edit(ids["v2"], "video", 1, new { title = "Relay notes (tab two)" })];
        var firstToken = (await world.Carla.PreviewRevisionAsync(submission, 2, first))["previewToken"]!.GetValue<string>();
        var secondToken = (await world.Carla.PreviewRevisionAsync(submission, 2, second))["previewToken"]!.GetValue<string>();
        var responses = await Task.WhenAll(
            world.Carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{submission}/revise", new { revision = 2, items = first, previewToken = firstToken }),
            world.Carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{submission}/revise", new { revision = 2, items = second, previewToken = secondToken }));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var stale = await MemberClient.ReadError(Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict);
        Assert.Equal("stale_revision", stale.Code);
        foreach (var response in responses)
        {
            response.Dispose();
        }
        Assert.Equal(3L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM submission_revisions WHERE submission_id = '{submission}'"));
        var detail = await world.Carla.JsonAsync($"/api/web/contributions/submissions/{submission}");
        Assert.Equal(3, detail["revision"]!.GetValue<int>());
        Assert.Equal([1, 2, 3], detail["revisions"]!.AsArray().Select(r => r!["revision"]!.GetValue<int>()).Order());

        // A standalone file version still goes live on a locked video.
        var (status, added, _) = await world.Cleo.AddVersionAsync(ids["v2"], new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal((HttpStatusCode.Created, "added"), (status, added!.Outcome));

        // The reviewer approves the latest revision only.
        Assert.Equal("stale_decision", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{submission}/approve", new { revision = 2 }, HttpStatusCode.Conflict)).Code);
        await world.Admin.ApproveAsync(submission, 3);
        await world.Admin.ApproveAsync(cleo, 1);
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.StartsWith("Relay notes (tab", (await world.Reader.RecordAsync(ids["v2"]))["title"]!.GetValue<string>(), StringComparison.Ordinal);
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M2-10")]
    public async Task The_close_operation_requires_a_transaction()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await using var scope = share.Services.CreateAsyncScope();
        var closer = scope.ServiceProvider.GetRequiredService<SubmissionCloser>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            closer.CloseAsync(Guid.NewGuid(), SubmissionStatuses.Closed, CloseReasons.Suspension, null, null, CancellationToken.None));
    }
}
