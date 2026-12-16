using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-15, storage half: a byte-identical optimized file is stored once and shared by uses with their own IDs and
/// visibility. Hiding one use makes its old URL fail while the other use still works; revealing it restores it.
/// Profile pictures are moderated by Administrators only. A new record and its image publish both or neither. The
/// content-report workflow (report, dismissal, routing) builds on these service methods in its own strand.
/// </summary>
public sealed class M3ImageUseTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-15")]
    public async Task A_byte_identical_file_is_stored_once_and_hiding_one_use_leaves_the_other_working()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var bytes = TestImages.Jpeg(1200, 800);
        var first = await carla.UploadAsync(bytes);
        var second = await cleo.UploadAsync(bytes);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
        Assert.Equal(2, (await images.StoredKeysAsync()).Count);

        var harbor = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbor at dawn", first.Id);
        var pier = await ImageScenario.PublishVideoWithImagesAsync(cleo, admin, "Pier at dusk", second.Id);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(first.Id));
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(second.Id));

        // Members without moderation rights cannot hide anything and learn nothing about the use.
        using (var denied = await carla.SendAsync(HttpMethod.Post, $"/api/web/review/images/{first.Id}/visibility", new { hidden = true, reason = "Mine." }))
        {
            await MemberClient.ReadError(denied, HttpStatusCode.NotFound);
        }
        Assert.Equal("required", (await admin.FailAsync(HttpMethod.Post, $"/api/web/review/images/{first.Id}/visibility", new { hidden = true }, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);

        var hidden = await admin.SetVisibilityAsync(first.Id, hidden: true);
        Assert.True(hidden["hidden"]!.GetValue<bool>());
        foreach (var member in new[] { rhea, carla, cleo })
        {
            Assert.Equal(HttpStatusCode.NotFound, await member.ImageStatusAsync(first.Id));
            Assert.Equal(HttpStatusCode.NotFound, await member.ImageStatusAsync(first.Id, thumbnail: true));
            Assert.Equal(HttpStatusCode.OK, await member.ImageStatusAsync(second.Id));
        }
        // Reviewers can still inspect it.
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(first.Id));
        var harborDocument = await rhea.RecordAsync(harbor);
        Assert.Null(harborDocument["imageIds"]);
        Assert.Null(harborDocument["coverImageId"]);
        Assert.Equal(second.Id, (await rhea.RecordAsync(pier))["coverImageId"]!.GetValue<string>());

        // Neither a draft nor a proposal can bring the hidden use back into a new record.
        using (var reuse = await cleo.SendAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { ImageScenario.VideoWithImages("Borrowed", "new-1", [first.Id]) } }))
        {
            Assert.Contains((await MemberClient.ReadError(reuse, HttpStatusCode.UnprocessableEntity)).Fields!, f => f.Code == "image_hidden");
        }

        await admin.SetVisibilityAsync(first.Id, hidden: false, reason: null);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(first.Id));
        Assert.Equal(first.Id, (await rhea.RecordAsync(harbor))["coverImageId"]!.GetValue<string>());
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM audit_log WHERE action = 'image.hidden'"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM audit_log WHERE action = 'image.revealed'"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Profile_pictures_are_moderated_by_administrators_only()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var moderator = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        using var response = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(600, 600));
        var picture = await MemberClient.Read<ProfilePictureDto>(response);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(picture.ImageId!));

        await moderator.FailAsync(HttpMethod.Post, $"/api/web/review/images/{picture.ImageId}/visibility",
            new { hidden = true, reason = "Offensive picture." }, HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(picture.ImageId!));

        await admin.SetVisibilityAsync(picture.ImageId!, hidden: true, reason: "Offensive picture.");
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(picture.ImageId!));
        Assert.Equal(HttpStatusCode.NotFound, await moderator.ImageStatusAsync(picture.ImageId!));
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(picture.ImageId!));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task A_new_record_and_its_image_publish_both_or_neither()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var cover = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var submitted = await carla.PreviewAndSubmitAsync(await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Night ferry", "new-1", [cover.Id])));
        var submission = submitted.SubmissionId!.Value;
        // While unpublished, the image reaches its author and reviewers only.
        Assert.Equal(HttpStatusCode.OK, await carla.ImageStatusAsync(cover.Id));
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(cover.Id));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(cover.Id));

        // The image fails the publication checks, so neither the record nor the image goes live.
        await admin.SetVisibilityAsync(cover.Id, hidden: true);
        using (var failed = await admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submission}/approve", new { revision = 1 }))
        {
            Assert.False(failed.IsSuccessStatusCode);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_references WHERE holder_kind IN ('record', 'revision')"));
        Assert.Equal("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{submission}'"));

        await admin.SetVisibilityAsync(cover.Id, hidden: false, reason: null);
        var decision = await admin.ApproveAsync(submission, 1);
        var video = decision.RecordIds!["new-1"];
        Assert.Equal(cover.Id, (await rhea.RecordAsync(video))["coverImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(cover.Id));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM image_references WHERE use_id = '{cover.Id}' AND holder_kind IN ('record', 'revision')"));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Proposals_may_reference_only_own_uploads_or_published_images_of_the_same_purpose()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");

        var carlas = await carla.UploadAsync(TestImages.Jpeg(640, 360));
        var portrait = await carla.UploadAsync(TestImages.Png(300, 400), "portrait");

        // Another member's private upload is unknown to Cleo, in drafts and previews alike.
        using (var draft = await cleo.SendAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { ImageScenario.VideoWithImages("Borrowed", "new-1", [carlas.Id]) } }))
        {
            var error = await MemberClient.ReadError(draft, HttpStatusCode.UnprocessableEntity);
            Assert.Contains(error.Fields!, f => f.Code == "image_not_found");
        }
        Assert.Equal(HttpStatusCode.NotFound, await cleo.ImageStatusAsync(carlas.Id));

        // A portrait cannot go into a video gallery.
        using (var wrongPurpose = await carla.SendAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { ImageScenario.VideoWithImages("Wrong purpose", "new-1", [portrait.Id]) } }))
        {
            Assert.Contains((await MemberClient.ReadError(wrongPurpose, HttpStatusCode.UnprocessableEntity)).Fields!, f => f.Code == "image_purpose_mismatch");
        }

        // Once published, the image may be reused by others for the same purpose. Publication then gives the new record its
        // own use of the same file (ClosureImageUseTests).
        await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Original", carlas.Id);
        var reuse = await cleo.CreateDraftAsync(ImageScenario.VideoWithImages("Reuse", "new-1", [carlas.Id]));
        Assert.Empty((await cleo.PreviewAsync(reuse)).Errors);
        var person = await carla.CreateDraftAsync(new { @ref = "new-1", type = "person", action = "create", document = new JsonObject { ["name"] = "Ada Example", ["portraitImageId"] = portrait.Id } });
        Assert.Empty((await carla.PreviewAsync(person)).Errors);
    }
    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Different_uploads_with_the_same_optimized_result_share_one_file()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        // The second upload carries an EXIF block the first lacks: different input bytes, the same pixels.
        var plain = TestImages.Jpeg(1200, 800);
        var withMetadata = TestImages.WithExif(plain, 1);
        Assert.NotEqual(plain.Length, withMetadata.Length);
        var first = await carla.UploadAsync(plain);
        var second = await carla.UploadAsync(withMetadata);

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
        Assert.Equal(2, (await images.StoredKeysAsync()).Count);
        var (_, a, _) = await carla.FetchImageAsync(first.Id);
        var (_, b, _) = await carla.FetchImageAsync(second.Id);
        Assert.Equal(a, b);
    }
}
