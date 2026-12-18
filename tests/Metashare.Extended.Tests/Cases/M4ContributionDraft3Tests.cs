using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The corrections of contract 1.0.0-draft.3 (decision record 0048): own match reports are paged, requests that
/// cannot be evaluated answer with the documented status and code, the removed previews and malformed path IDs match
/// no operation, an image upload's operation ID covers its purpose, and a status checkpoint ages from the start of
/// the run that produced it.
/// </summary>
public sealed class M4ContributionDraft3Tests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M4-02")]
    [Trait("Case", "M4-09")]
    public async Task Own_match_reports_are_paged_by_cursor_with_the_most_recently_changed_first()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var supplier = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute")).Secret);
        using var client = new ContributionClient(share, (await rhea.CreateApiKeyAsync("Living room", "read", "confirm")).Secret);

        var reported = new List<string>();
        foreach (var (title, number) in new[] { ("Harbor at dawn", 4601), ("Pier at dusk", 4602), ("Lighthouse at noon", 4603) })
        {
            var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title })))["v"];
            var version = (await supplier.PostAsync($"videos/{video}/versions", new { oshash = HashScenario.Hash(number) })).Expect(HttpStatusCode.Created).Json["version"]!.Str("id");
            share.Clock.Advance(TimeSpan.FromMinutes(1));
            reported.Add((await client.PostAsync($"videos/{video}/versions/{version}/reports", new { explanation = "The file is the trailer." }))
                .Expect(HttpStatusCode.Created).Json.Str("id"));
        }
        reported.Reverse();

        // Without parameters a short list fits one page and names no next page.
        var whole = (await client.GetAsync("match-reports")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(reported, whole["items"]!.AsArray().Select(r => r!.Str("id")));
        Assert.Null(whole["next"]);

        // Two per page: the cursor continues after the last report of the page, and the last page names no next one.
        var first = (await client.GetAsync("match-reports?limit=2")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(reported.Take(2), first["items"]!.AsArray().Select(r => r!.Str("id")));
        var rest = (await client.GetAsync($"match-reports?limit=2&cursor={first.Str("next")}")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(reported.Skip(2), rest["items"]!.AsArray().Select(r => r!.Str("id")));
        Assert.Null(rest["next"]);

        // A page that ends exactly at the last report names no next page either.
        var exact = (await client.GetAsync("match-reports?limit=3")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(3, exact["items"]!.AsArray().Count);
        Assert.Null(exact["next"]);

        (await client.GetAsync("match-reports?cursor=not-a-cursor")).Expect(HttpStatusCode.BadRequest, "invalid_cursor");
        (await client.GetAsync("match-reports?limit=0")).Expect(HttpStatusCode.BadRequest, "invalid_request");
        (await client.GetAsync("match-reports?limit=101")).Expect(HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    [Trait("Case", "M4-10")]
    public async Task Requests_that_cannot_be_evaluated_answer_with_the_documented_status_and_code()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        // An unknown status filter is a bad parameter like any other.
        var status = (await client.GetAsync("submissions?status=bogus")).Expect(HttpStatusCode.BadRequest, "invalid_request");
        Assert.Equal(("status", "invalid_status"), (status.Json["fields"]![0]!.Str("field"), status.Json["fields"]![0]!.Str("code")));
        (await client.GetAsync("submissions?status=pending")).Expect(HttpStatusCode.OK);

        // Deleting a draft needs its version as a query parameter; without it nothing is deleted.
        var draft = (await client.PostAsync("drafts", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind Pictures" })))).Expect(HttpStatusCode.Created).Json;
        var draftId = draft.Str("id");
        var missing = (await client.SendAsync(HttpMethod.Delete, $"drafts/{draftId}", null)).Expect(HttpStatusCode.BadRequest, "invalid_request");
        Assert.Equal("version", missing.Json["fields"]![0]!.Str("field"));
        (await client.GetAsync($"drafts/{draftId}")).Expect(HttpStatusCode.OK);

        // Validation answers 200 for content problems, and 422 like the write for a request it cannot evaluate.
        var empty = (await client.PostAsync("proposals/validate", new JsonObject(), operationKey: null)).Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal("items", empty.Json["fields"]![0]!.Str("field"));
        var versionless = (await client.PostAsync($"drafts/{draftId}/validate", new JsonObject(), operationKey: null)).Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal("version", versionless.Json["fields"]![0]!.Str("field"));
        var content = (await client.PostAsync("proposals/validate", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "" })), operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.False(content["valid"]!.GetValue<bool>());
        var submission = (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Southwind Pictures" })))).Expect(HttpStatusCode.Created).SubmissionId();
        var revisionless = (await client.PostAsync($"submissions/{submission}/validate", new JsonObject(), operationKey: null)).Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal("revision", revisionless.Json["fields"]![0]!.Str("field"));
        var unknown = (await client.PostAsync($"submissions/{submission}/validate", new { revision = 9 }, operationKey: null)).Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        Assert.Equal("unknown_revision", unknown.Json["fields"]![0]!.Str("code"));

        // The removed previews and a path ID that is not a UUID match no operation: 404 before authentication.
        foreach (var path in new[] { "proposals/preview", $"drafts/{draftId}/preview", $"submissions/{submission}/preview" })
        {
            (await client.PostAsync(path, new JsonObject(), operationKey: null)).Expect(HttpStatusCode.NotFound, "not_found");
        }
        foreach (var path in new[] { "drafts/not-a-uuid", "submissions/not-a-uuid", "match-reports/not-a-uuid" })
        {
            var notFound = (await client.GetAsync(path)).Expect(HttpStatusCode.NotFound, "not_found");
            Assert.Null(notFound.Header("X-RateLimit-Remaining"));
            // The link leads to the guide this share serves for its own version.
            Assert.Equal("https://share.test/api-docs/contribution-v1.md#error-codes", notFound.Json.Str("documentation"));
        }
        using var anonymous = new ContributionClient(share.NewApiClient(null));
        (await anonymous.GetAsync("drafts/not-a-uuid")).Expect(HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    [Trait("Case", "M4-09")]
    public async Task An_image_upload_under_a_used_operation_id_for_another_purpose_is_refused()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        var bytes = TestImages.Jpeg(800, 800);
        var operation = ContributionClient.NewOperationKey();
        var upload = (await client.UploadAsync(bytes, "video", operationKey: operation)).Expect(HttpStatusCode.Created);
        Assert.Equal("video", upload.Json.Str("purpose"));

        // The same bytes for another purpose are a different upload, not a retry.
        (await client.UploadAsync(bytes, "portrait", operationKey: operation)).Expect(HttpStatusCode.Conflict, "idempotency_key_reused");

        // The same purpose replays the first upload.
        var retried = (await client.UploadAsync(bytes, "video", operationKey: operation)).Expect(HttpStatusCode.Created);
        Assert.Equal("true", retried.Header("Idempotency-Replayed"));
        Assert.Equal(upload.Json.Str("id"), retried.Json.Str("id"));

        // A new operation ID uploads the portrait.
        var portrait = (await client.UploadAsync(bytes, "portrait")).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("portrait", portrait.Str("purpose"));
        Assert.NotEqual(upload.Json.Str("id"), portrait.Str("id"));
    }

    [Fact]
    [Trait("Case", "M4-08")]
    public async Task A_checkpoint_ages_from_the_start_of_the_paged_run_that_produced_it()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        var checkpoint = (await client.GetAsync("submissions")).Expect(HttpStatusCode.OK).Json.Str("checkpoint");
        foreach (var name in new[] { "Northwind Pictures", "Southwind Pictures" })
        {
            (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name })))).Expect(HttpStatusCode.Created);
        }

        // The run reads its journal position on the first page and finishes two days later.
        var first = (await client.GetAsync($"submission-changes?checkpoint={checkpoint}&limit=1")).Expect(HttpStatusCode.OK).Json;
        Assert.Single(first["items"]!.AsArray());
        share.Clock.Advance(TimeSpan.FromDays(2));
        var last = (await client.GetAsync($"submission-changes?cursor={first.Str("next")}&limit=1")).Expect(HttpStatusCode.OK).Json;
        Assert.Single(last["items"]!.AsArray());
        Assert.Null(last["next"]);
        var next = last.Str("checkpoint");

        // Six days after the run began the checkpoint still works.
        share.Clock.Advance(TimeSpan.FromDays(4));
        Assert.Empty((await client.GetAsync($"submission-changes?checkpoint={next}")).Expect(HttpStatusCode.OK).Json["items"]!.AsArray());

        // Seven days after the run began it has expired, although its last page is only five days old: the journal
        // behind its position is kept for eight days from the first page, not from the last.
        share.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromHours(1));
        (await client.GetAsync($"submission-changes?checkpoint={next}")).Expect(HttpStatusCode.Gone, "checkpoint_expired");
    }
}
