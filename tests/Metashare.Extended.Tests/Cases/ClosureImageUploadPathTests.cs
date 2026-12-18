using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The image paths the web catalog upload test did not cover (reconciliation, built without a dedicated test): the
/// Contribution API upload, profile pictures, the share logo, and a file that fails to decode never touch the server's
/// disk; a 21st image is refused through the Contribution API as in the web app; and a published image stays
/// deliverable while a proposed replacement waits for review, is rejected, or is withdrawn.
/// </summary>
[Collection(NoDiskWritesCollection.Name)]
public sealed class ClosureImageUploadPathTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-20")]
    public async Task Api_uploads_profile_pictures_the_share_logo_and_a_failed_decode_never_touch_the_disk()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var apiUpload = TestImages.LargeJpeg(3L * 1024 * 1024);
        var picture = TestImages.Jpeg(1200, 1200, quality: 97);
        var logo = TestImages.Png(1600, 800);
        // A JPEG header followed by noise: the decoder refuses it.
        var broken = TestImages.Jpeg(64, 64).Take(32).Concat(System.Security.Cryptography.RandomNumberGenerator.GetBytes(512 * 1024)).ToArray();

        using var watch = NoDiskWrites.Start(share);
        var uploaded = (await client.UploadAsync(apiUpload)).Expect(HttpStatusCode.Created).Json;
        var (_, apiDelivered, apiResponse) = await carla.FetchImageAsync(uploaded["id"]!.GetValue<string>());
        apiResponse.Dispose();
        using (var response = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", picture))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }
        var pictureId = (await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;
        var (_, pictureDelivered, pictureResponse) = await carla.FetchImageAsync(pictureId);
        pictureResponse.Dispose();
        using (var response = await admin.SendImageAsync(HttpMethod.Put, "/api/web/admin/share-logo", logo, "image/png"))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }
        using var anonymous = share.NewApiClient(null);
        var logoDelivered = await anonymous.GetByteArrayAsync("/api/web/share/logo");
        var failed = await carla.FailUploadAsync(broken, HttpStatusCode.UnprocessableEntity);
        Assert.Contains(failed.Code, new[] { "image_processing_failed", "unsupported_image_type" });

        Assert.NotEmpty(apiDelivered);
        Assert.NotEmpty(pictureDelivered);
        Assert.NotEmpty(logoDelivered);
        await watch.AssertNothingWrittenAsync();
    }

    [Fact]
    [Trait("Case", "M3-14")]
    public async Task A_21st_image_is_refused_through_the_contribution_api()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var ids = new List<string>();
        for (var i = 0; i < 21; i++)
        {
            ids.Add((await client.UploadAsync(TestImages.Png(200 + i, 120))).Expect(HttpStatusCode.Created).Json["id"]!.GetValue<string>());
        }

        var tooMany = ApiItems.Proposal(ApiItems.Create("new-1", "video", new { title = "Twenty-one stills", imageIds = ids }));
        var preview = (await client.PostAsync("proposals/validate", tooMany, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.False(preview["valid"]!.GetValue<bool>());
        Assert.Contains(preview["errors"]!.AsArray(), e => e!["field"]?.GetValue<string>() == "imageIds" && e["code"]!.GetValue<string>() == "too_many_items");
        Assert.Null(preview["previewToken"]);
        var submitted = await client.PostAsync("proposals", tooMany);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submitted.Status);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"));

        var twenty = ApiItems.Proposal(ApiItems.Create("new-1", "video", new { title = "Twenty stills", imageIds = ids.Take(20).ToArray() }));
        var valid = (await client.PostAsync("proposals/validate", twenty, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.True(valid["valid"]!.GetValue<bool>(), valid.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task The_published_image_stays_deliverable_while_a_replacement_is_pending_rejected_or_withdrawn()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await rhea.CreateApiKeyAsync("Library")).Secret);
        var published = await admin.UploadAsync(TestImages.Jpeg(1280, 720));
        var video = (await admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("Harbor at dawn", "v", [published.Id])))["v"];

        async Task AssertPublishedImageAsync()
        {
            Assert.Equal(published.Id, (await rhea.RecordAsync(video))["coverImageId"]!.GetValue<string>());
            Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(published.Id));
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{published.Id}")).StatusCode);
        }

        async Task<Guid> ProposeReplacementAsync()
        {
            var replacement = await carla.UploadAsync(TestImages.Jpeg(1024, 576));
            var revision = (await carla.GetAsync<JsonObject>($"/api/web/records/{video}"))["revision"]!.GetValue<int>();
            var draft = await carla.CreateDraftAsync(M2Scenario.Edit(video, "video", revision, new { title = "Harbor at dawn", imageIds = new[] { replacement.Id } }));
            var submitted = await carla.PreviewAndSubmitAsync(draft);
            Assert.Equal("submitted", submitted.Outcome);
            Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(replacement.Id));
            return submitted.SubmissionId!.Value;
        }

        // Pending review: the published image stays.
        var pending = await ProposeReplacementAsync();
        await AssertPublishedImageAsync();

        // Rejected: still the published image.
        await admin.RejectAsync(pending, 1, "Keep the current cover.");
        await AssertPublishedImageAsync();

        // Withdrawn: still the published image.
        var withdrawn = await ProposeReplacementAsync();
        await carla.WithdrawAsync(withdrawn);
        await AssertPublishedImageAsync();

        // Approved: the replacement goes live and the earlier image stays stored for the retained revision.
        var approved = await ProposeReplacementAsync();
        await admin.ApproveAsync(approved, 1);
        Assert.NotEqual(published.Id, (await rhea.RecordAsync(video))["coverImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{published.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(published.Id));
    }
}
