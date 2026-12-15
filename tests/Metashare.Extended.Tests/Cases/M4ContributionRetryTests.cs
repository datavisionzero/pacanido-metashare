using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-09: operation IDs make writes safe to retry. A concurrent retry and a retry after key rotation return the
/// original outcome without a second effect, a different payload under the same operation ID conflicts, stale
/// unresolved revisions and outdated catalog edits are refused with the conflicts, and no error discloses another
/// author's private data.
/// </summary>
public sealed class M4ContributionRetryTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-09")]
    public async Task Concurrent_retries_and_retries_after_key_rotation_return_the_original_outcome_and_a_different_payload_conflicts()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var first = await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions");
        using var client = new ContributionClient(share, first.Secret);
        using var twin = new ContributionClient(share, first.Secret);
        var proposal = ApiItems.Proposal(
            ApiItems.Create("new-video", "video", new { title = "Harbor Lights", studioIds = new[] { "new-studio" } }, new { oshash = HashScenario.Hash(901) }),
            ApiItems.Create("new-studio", "studio", new { name = "Northwind Pictures" }));

        // Two copies of the same request race; one acts, the other waits for it and replays its outcome.
        var operation = ContributionClient.NewOperationKey();
        var racing = await Task.WhenAll(client.PostAsync("proposals", proposal, operation), twin.PostAsync("proposals", proposal, operation));
        Assert.All(racing, r => r.Expect(HttpStatusCode.Created));
        Assert.Equal(racing[0].Json.Str("submissionId"), racing[1].Json.Str("submissionId"));
        Assert.Single(racing, r => r.Header("Idempotency-Replayed") == "true");
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM submissions"));

        // The member rotates the key; the retry with the new key returns the same outcome.
        var second = await carla.CreateApiKeyAsync("Organizer 2", "read", "contribute", "manage_submissions");
        using (var revoke = await carla.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{first.Key.Id}"))
        {
            Assert.True(revoke.IsSuccessStatusCode);
        }
        using var rotated = new ContributionClient(share, second.Secret);
        var retried = (await rotated.PostAsync("proposals", proposal, operation)).Expect(HttpStatusCode.Created);
        Assert.Equal("true", retried.Header("Idempotency-Replayed"));
        Assert.Equal(racing[0].Json.ToJsonString(), retried.Json.ToJsonString());
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM submissions"));

        // The same operation ID with different content, or for another operation, conflicts and changes nothing.
        var other = ApiItems.Proposal(ApiItems.Create("new-studio", "studio", new { name = "Northwind Films" }));
        (await rotated.PostAsync("proposals", other, operation)).Expect(HttpStatusCode.Conflict, "idempotency_key_reused");
        (await rotated.PostAsync("drafts", proposal, operation)).Expect(HttpStatusCode.Conflict, "idempotency_key_reused");
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM submissions"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM drafts"));

        // A refused write leaves no receipt: after fixing the cause, the same operation ID may act.
        var invalid = ApiItems.Proposal(ApiItems.Create("bad", "studio", new { name = "" }));
        var fixOperation = ContributionClient.NewOperationKey();
        (await rotated.PostAsync("proposals", invalid, fixOperation)).Expect(HttpStatusCode.UnprocessableEntity);
        (await rotated.PostAsync("proposals", other, fixOperation)).Expect(HttpStatusCode.Created);

        // Receipts hold identifiers and outcomes only, never the content or file hashes, and expire after 24 hours.
        var stored = await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT string_agg(result::text || operation || payload_digest, ' ') FROM api_operation_receipts") ?? "";
        Assert.DoesNotContain("Northwind", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(HashScenario.Hash(901), stored, StringComparison.Ordinal);
        share.Clock.Advance(TimeSpan.FromHours(25));
        await share.RunDueActionsAsync();
        share.Clock.Advance(TimeSpan.FromDays(1));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM api_operation_receipts"));
    }

    [Fact]
    [Trait("Case", "M4-09")]
    public async Task Stale_revisions_merge_when_independent_and_are_refused_with_conflicts_until_resolved()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        var id = (await client.PostAsync("proposals", ApiItems.Proposal(
            ApiItems.Create("new-person", "person", new { name = "Ada Lindqvist", birthDate = "1990-05-01" })))).Expect(HttpStatusCode.Created).SubmissionId();

        // The member changes the birth date in the web app: revision 2.
        await carla.ReviseAsync(id, 1, M2Scenario.Create("new-person", "person", new { name = "Ada Lindqvist", birthDate = "1990-06-01" }));

        // From revision 1, an independent change merges onto revision 2 and keeps the web change.
        var merged = (await client.PostAsync($"submissions/{id}/revisions", new
        {
            revision = 1,
            items = new[] { ApiItems.Patch("new-person", new { description = "Actor from Bergen." }) },
        })).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(3, merged["revision"]!.GetValue<int>());
        var person = (await client.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.OK).Json["items"]![0]!["document"]!;
        Assert.Equal("1990-06-01", person.Str("birthDate"));
        Assert.Equal("Actor from Bergen.", person.Str("description"));

        // A change of the same field from revision 1 conflicts with the web change and is refused with the conflict.
        var stale = (await client.PostAsync($"submissions/{id}/revisions", new
        {
            revision = 1,
            items = new[] { ApiItems.Patch("new-person", new { birthDate = (string?)null }) },
        })).Expect(HttpStatusCode.Conflict, "stale_revision");
        Assert.Equal(3, stale.Json["details"]!["currentRevision"]!.GetValue<int>());
        var conflict = Assert.Single(stale.Json["details"]!["conflicts"]!.AsArray())!;
        Assert.Equal("birthDate", conflict.Str("field"));
        Assert.Equal("1990-06-01", conflict.Str("current"));
        Assert.Null(conflict["proposed"]);
        Assert.Equal(3, (await client.GetAsync($"submissions/{id}")).Json["revision"]!.GetValue<int>());

        // With a resolution the same change goes through on top of the current revision.
        var resolved = (await client.PostAsync($"submissions/{id}/revisions", new
        {
            revision = 1,
            items = new[] { ApiItems.Patch("new-person", new { birthDate = (string?)null }) },
            resolutions = new[] { new { @ref = "new-person", field = "birthDate", choice = "proposed" } },
        })).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(4, resolved["revision"]!.GetValue<int>());
        person = (await client.GetAsync($"submissions/{id}")).Json["items"]![0]!["document"]!;
        Assert.Null(person["birthDate"]);
        Assert.Equal("Actor from Bergen.", person.Str("description"));

        // An outdated draft version is always refused.
        var draft = (await client.PostAsync("drafts", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind Pictures" })))).Expect(HttpStatusCode.Created).Json;
        (await client.SendAsync(HttpMethod.Patch, $"drafts/{draft.Str("id")}", new { version = 1, items = new[] { ApiItems.Patch("s", new { name = "Northwind Films" }) } })).Expect(HttpStatusCode.OK);
        var outdated = (await client.SendAsync(HttpMethod.Patch, $"drafts/{draft.Str("id")}", new { version = 1, items = new[] { ApiItems.Patch("s", new { name = "Other" }) } }))
            .Expect(HttpStatusCode.Conflict, "draft_conflict");
        Assert.Equal(2, outdated.Json["details"]!["currentVersion"]!.GetValue<int>());
        (await client.PostAsync($"drafts/{draft.Str("id")}/submit", new { version = 1 })).Expect(HttpStatusCode.Conflict, "draft_conflict");
    }

    [Fact]
    [Trait("Case", "M4-09")]
    public async Task Outdated_catalog_edits_conflict_until_resolved_and_no_error_discloses_another_authors_private_data()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dawn", publishedOn = "2025-11-01" })))["v"];
        var other = (await admin.PublishDirectlyAsync(M2Scenario.Create("w", "video", new { title = "Pier at dusk" })))["w"];
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        // The record moves to revision 2 with a new date; an edit from revision 1 of the same field conflicts.
        var current = await admin.RecordAsync(video);
        current["publishedOn"] = "2025-11-03";
        await admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, current));
        var edit = ApiItems.Proposal(ApiItems.Edit(video, "video", 1, new { publishedOn = "2025-11-02", description = "A night walk." }));
        var refused = (await client.PostAsync("proposals", edit)).Expect(HttpStatusCode.Conflict, "merge_conflicts");
        var conflict = Assert.Single(refused.Json["details"]!["conflicts"]!.AsArray())!;
        Assert.Equal("publishedOn", conflict.Str("field"));
        Assert.Equal("2025-11-02", conflict.Str("proposed"));
        Assert.Equal("2025-11-03", conflict.Str("current"));
        Assert.Equal("2025-11-01", conflict.Str("base"));
        edit["resolutions"] = new JsonArray(new JsonObject { ["ref"] = video, ["field"] = "publishedOn", ["choice"] = "current" });
        var id = (await client.PostAsync("proposals", edit)).Expect(HttpStatusCode.Created).SubmissionId();
        var proposed = (await client.GetAsync($"submissions/{id}")).Json["items"]![0]!;
        Assert.Equal("A night walk.", proposed["changes"]!.Str("description"));
        Assert.Null(proposed["changes"]!["publishedOn"]);

        // Cleo's open submission locks the other video: Carla learns that it is locked, not by whom or which submission.
        var cleoSubmission = await cleo.SubmitForReviewAsync(M2Scenario.Edit(other, "video", 1, new { title = "Pier at dusk", description = "Private draft text of Cleo." }));
        var locked = (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Edit(other, "video", 1, new { description = "Mine." }))))
            .Expect(HttpStatusCode.Conflict, "records_locked");
        Assert.Equal([other], M4ContributionDiscoveryTests.Strings(locked.Json["details"]!["lockedRecordIds"]));
        var record = (await client.GetAsync($"records/{other}")).Expect(HttpStatusCode.OK).Json;
        Assert.True(record["lock"]!["locked"]!.GetValue<bool>());
        Assert.False(record["lock"]!["yours"]!.GetValue<bool>());
        Assert.Null(record["lock"]!["submissionId"]);
        foreach (var text in new[] { locked.Text, record.ToJsonString() })
        {
            Assert.DoesNotContain("cleo", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(cleoSubmission.ToString(), text, StringComparison.Ordinal);
            Assert.DoesNotContain("Private draft text", text, StringComparison.Ordinal);
        }

        // Another author's submission, comments, drafts, and uploads are not found, whatever the operation.
        var cleoDraft = await cleo.CreateDraftAsync(CatalogScenario.NewVideo("Cleo's secret"));
        foreach (var call in new[]
        {
            await client.GetAsync($"submissions/{cleoSubmission}"),
            await client.GetAsync($"submissions/{cleoSubmission}/comments"),
            await client.PostAsync($"submissions/{cleoSubmission}/comments", new { body = "Hello" }),
            await client.PostAsync($"submissions/{cleoSubmission}/withdraw", new { revision = 1 }),
            await client.PostAsync($"submissions/{cleoSubmission}/revisions", new { revision = 1, items = new[] { ApiItems.Patch(other, new { description = "x" }) } }),
            await client.PostAsync($"submissions/{cleoSubmission}/copy-to-draft", null),
            await client.GetAsync($"drafts/{cleoDraft.Id}"),
            await client.SendAsync(HttpMethod.Delete, $"drafts/{cleoDraft.Id}?version=1", null),
        })
        {
            call.Expect(HttpStatusCode.NotFound);
            Assert.DoesNotContain("Cleo", call.Text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.StartsWith("pending/", await ReviewScenario.SubmissionStateAsync(share, cleoSubmission), StringComparison.Ordinal);
    }
}
