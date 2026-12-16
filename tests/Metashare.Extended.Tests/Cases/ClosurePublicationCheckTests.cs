using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Publication validates the published representation against pacanido's pinned schema and size limits before it
/// commits, and names the offending record or image (vision 817): every artwork file must fit 16 MiB, and a document
/// the schema refuses publishes nothing.
/// </summary>
public sealed class ClosurePublicationCheckTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    /// <summary>200 characters to a member, each an "e" with a combining acute accent; 400 code points to pacanido.</summary>
    private static readonly string CombiningTitle = string.Concat(Enumerable.Repeat("é", 200));

    private static async Task<ErrorDto> SubmitFailsAsync(MemberClient member, DraftDto draft)
    {
        var preview = await member.PreviewAsync(draft);
        Assert.Empty(preview.Errors);
        using var response = await member.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = preview.PreviewToken });
        return await MemberClient.ReadError(response, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    [Trait("Case", "M4-07")]
    public async Task A_video_the_pinned_schema_refuses_publishes_nothing_and_the_refusal_names_the_field()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        // The share counts 200 characters, within its 255; the schema counts 400 code points, more than its 255.
        var draft = await admin.CreateDraftAsync(CatalogScenario.NewVideo(CombiningTitle));
        var error = await SubmitFailsAsync(admin, draft);
        Assert.Equal("schema_mismatch", error.Code);
        Assert.Equal("video", error.Details!["type"].GetString());
        Assert.Equal("title", error.Details["field"].GetString());
        Assert.Equal("new-1", error.Details["ref"].GetString());
        Assert.Equal("/video/title", error.Details["pointer"].GetString());
        Assert.Contains("title", error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));

        // A shared record is checked as its own collection item too.
        var person = await admin.CreateDraftAsync(M2Scenario.Create("p", "person", new { name = CombiningTitle }));
        var refused = await SubmitFailsAsync(admin, person);
        Assert.Equal(("schema_mismatch", "person", "name"), (refused.Code, refused.Details!["type"].GetString(), refused.Details["field"].GetString()));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));

        // A valid document publishes as before.
        var valid = await admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Harbor at dawn", "v"));
        Assert.Single(valid);
    }

    [Fact]
    [Trait("Case", "M4-07")]
    public async Task An_artwork_file_over_16_MiB_is_refused_at_publication_and_the_refusal_names_the_image()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var (small, large) = (await carla.UploadAsync(TestImages.Jpeg(640, 360)), await carla.UploadAsync(TestImages.Jpeg(1280, 720)));
        var submitted = await carla.PreviewAndSubmitAsync(await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Harbor at dawn", "new-1", [small.Id, large.Id])));

        // A stored file over the limit, as an older version or a restore could have left it.
        await M2Scenario.ExecuteAsync(share.Database,
            $"UPDATE image_files SET byte_size = {(16 * 1024 * 1024) + 1} WHERE sha256 = (SELECT file_sha256 FROM image_uses WHERE id = '{large.Id}')");
        using (var refused = await admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submitted.SubmissionId}/approve", new { revision = 1 }))
        {
            var error = await MemberClient.ReadError(refused, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("artwork_too_large", error.Code);
            Assert.Equal(large.Id, error.Details!["imageId"].GetString());
            Assert.Equal("imageIds", error.Details["field"].GetString());
            Assert.Equal("new-1", error.Details["ref"].GetString());
            Assert.Equal(16L * 1024 * 1024, error.Details["maximumBytes"].GetInt64());
            Assert.Contains(large.Id, error.Message, StringComparison.Ordinal);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
        Assert.Equal("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{submitted.SubmissionId}'"));

        // Exactly 16 MiB fits.
        await M2Scenario.ExecuteAsync(share.Database,
            $"UPDATE image_files SET byte_size = {16 * 1024 * 1024} WHERE sha256 = (SELECT file_sha256 FROM image_uses WHERE id = '{large.Id}')");
        var decision = await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        Assert.Equal(2, (await carla.RecordAsync(decision.RecordIds!["new-1"]))["imageIds"]!.AsArray().Count);
    }
}
