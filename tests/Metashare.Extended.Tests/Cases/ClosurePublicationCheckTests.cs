using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The published representation is validated against pacanido's pinned schema and size limits, and the offending record
/// or image is named (vision 817): every artwork file must fit 16 MiB, and a document the schema refuses publishes
/// nothing. The check runs at preview and submission, through the web app and the Contribution API, so the author learns
/// of it at once and nothing waits in the queue to fail at approval; publication checks again before it commits.
/// </summary>
public sealed class ClosurePublicationCheckTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    /// <summary>200 characters to a member, each an "e" with a combining acute accent; 400 code points to pacanido.</summary>
    private static readonly string CombiningTitle = string.Concat(Enumerable.Repeat("e\u0301", 200));

    /// <summary>The web preview names the record and field and gives no token, so the draft cannot be submitted.</summary>
    private static async Task<IssueDto> PreviewAndSubmitFailAsync(MemberClient member, DraftDto draft)
    {
        var preview = await member.PreviewAsync(draft);
        var issue = Assert.Single(preview.Errors);
        // Without a valid preview the web app cannot submit; nothing enters the queue.
        Assert.Null(preview.PreviewToken);
        using (var response = await member.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit", new { version = draft.Version }))
        {
            Assert.Equal("preview_outdated", (await MemberClient.ReadError(response, HttpStatusCode.Conflict)).Code);
        }
        return issue;
    }

    [Fact]
    [Trait("Case", "M4-07")]
    public async Task A_video_the_pinned_schema_refuses_is_refused_at_preview_and_submission_and_the_refusal_names_the_field()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        // The share counts 200 characters, within its 255; the schema counts 400 code points, more than its 255.
        var draft = await carla.CreateDraftAsync(CatalogScenario.NewVideo(CombiningTitle));
        var issue = await PreviewAndSubmitFailAsync(carla, draft);
        Assert.Equal(("schema_mismatch", "new-1", "title"), (issue.Code, issue.Ref, issue.Field));
        Assert.Contains("title", issue.Message, StringComparison.Ordinal);

        // A shared record is checked as its own collection item too, also for a direct publication.
        var person = await admin.CreateDraftAsync(M2Scenario.Create("p", "person", new { name = CombiningTitle }));
        var personIssue = await PreviewAndSubmitFailAsync(admin, person);
        Assert.Equal(("schema_mismatch", "p", "name"), (personIssue.Code, personIssue.Ref, personIssue.Field));

        // The Contribution API previews through the same check, and a submission without a preview is refused with the
        // record and field before it reaches the queue.
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var proposal = ApiItems.Proposal(ApiItems.Create("new-1", "video", new { title = CombiningTitle }));
        var apiPreview = (await client.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.False(apiPreview["valid"]!.GetValue<bool>());
        var apiIssue = Assert.Single(apiPreview["errors"]!.AsArray())!;
        Assert.Equal(("schema_mismatch", "new-1", "title"),
            (apiIssue["code"]!.GetValue<string>(), apiIssue["ref"]!.GetValue<string>(), apiIssue["field"]!.GetValue<string>()));
        var error = (await client.PostAsync("proposals", proposal)).Expect(HttpStatusCode.UnprocessableEntity).Json;
        Assert.Equal("schema_mismatch", error["code"]!.GetValue<string>());
        Assert.Equal("video", error["details"]!["type"]!.GetValue<string>());
        Assert.Equal("title", error["details"]!["field"]!.GetValue<string>());
        Assert.Equal("new-1", error["details"]!["ref"]!.GetValue<string>());
        Assert.Equal("/video/title", error["details"]!["pointer"]!.GetValue<string>());
        using var adminClient = new ContributionClient(share, (await admin.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var direct = (await adminClient.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("p", "person", new { name = CombiningTitle }))))
            .Expect(HttpStatusCode.UnprocessableEntity).Json;
        Assert.Equal(("schema_mismatch", "person", "name"),
            (direct["code"]!.GetValue<string>(), direct["details"]!["type"]!.GetValue<string>(), direct["details"]!["field"]!.GetValue<string>()));
        // Nothing reached the queue, so no Moderator ever approves it into a failure, and nothing was published.
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));

        // A valid document publishes as before.
        var valid = await admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Harbor at dawn", "v"));
        Assert.Single(valid);
    }

    [Fact]
    [Trait("Case", "M4-07")]
    public async Task An_artwork_file_over_16_MiB_is_refused_at_preview_submission_and_publication_and_the_refusal_names_the_image()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var (small, large) = (await carla.UploadAsync(TestImages.Jpeg(640, 360)), await carla.UploadAsync(TestImages.Jpeg(1280, 720)));
        async Task SizeAsync(long bytes) => await M2Scenario.ExecuteAsync(share.Database,
            $"UPDATE image_files SET byte_size = {bytes} WHERE sha256 = (SELECT file_sha256 FROM image_uses WHERE id = '{large.Id}')");

        // A stored file over the limit, as an older version or a restore could have left it: the preview names the image.
        await SizeAsync((16 * 1024 * 1024) + 1);
        var draft = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Harbor at dawn", "new-1", [small.Id, large.Id]));
        var issue = await PreviewAndSubmitFailAsync(carla, draft);
        Assert.Equal(("artwork_too_large", "new-1", "imageIds"), (issue.Code, issue.Ref, issue.Field));
        Assert.Contains(large.Id, issue.Message, StringComparison.Ordinal);
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var error = (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("new-1", "video", new { title = "Harbor at dawn", imageIds = new[] { small.Id, large.Id } }))))
            .Expect(HttpStatusCode.UnprocessableEntity).Json;
        Assert.Equal("artwork_too_large", error["code"]!.GetValue<string>());
        Assert.Equal(large.Id, error["details"]!["imageId"]!.GetValue<string>());
        Assert.Equal(16L * 1024 * 1024, error["details"]!["maximumBytes"]!.GetValue<long>());
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"));

        // A file that grows after submission is still refused at approval: publication has the last word.
        await SizeAsync(16 * 1024 * 1024);
        var submitted = await carla.PreviewAndSubmitAsync(draft);
        await SizeAsync((16 * 1024 * 1024) + 1);
        using (var refused = await admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submitted.SubmissionId}/approve", new { revision = 1 }))
        {
            var approval = await MemberClient.ReadError(refused, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("artwork_too_large", approval.Code);
            Assert.Equal(large.Id, approval.Details!["imageId"].GetString());
            Assert.Equal("imageIds", approval.Details["field"].GetString());
            Assert.Equal("new-1", approval.Details["ref"].GetString());
            Assert.Contains(large.Id, approval.Message, StringComparison.Ordinal);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
        Assert.Equal("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{submitted.SubmissionId}'"));

        // Exactly 16 MiB fits.
        await SizeAsync(16 * 1024 * 1024);
        var decision = await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        Assert.Equal(2, (await carla.RecordAsync(decision.RecordIds!["new-1"]))["imageIds"]!.AsArray().Count);
    }
}
