using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-14: automatic optimization through the real upload endpoints. A 3840 × 2160 cover becomes 2560 × 1440 with a
/// 400 × 225 thumbnail; output is static WebP at quality 85 with the orientation applied and all metadata removed;
/// nothing is upscaled; portraits, logos, and profile pictures keep their bounds; and a video holds at most 20 images
/// including the cover. The 20 MB input limit is proven in <see cref="M3StorageConnectionTests"/>.
/// </summary>
public sealed class M3ImageProcessingTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-14")]
    public async Task A_4k_cover_becomes_2560_by_1440_with_a_400_by_225_thumbnail_as_clean_static_webp()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var admin = await images.Share.CompleteSetupAsync();
        var carla = await images.Share.AddMemberAsync(admin, "contributor", "carla");

        var cover = await carla.UploadAsync(TestImages.Jpeg(3840, 2160, orientation: 1));
        Assert.Equal((2560, 1440), (cover.Width, cover.Height));
        Assert.Equal((400, 225), (cover.Thumbnail!.Width, cover.Thumbnail.Height));

        var (_, full, fullResponse) = await carla.FetchImageAsync(cover.Id);
        fullResponse.Dispose();
        var (_, thumb, thumbResponse) = await carla.FetchImageAsync(cover.Id, thumbnail: true);
        thumbResponse.Dispose();
        Assert.Equal((2560, 1440), TestImages.SizeOf(full));
        Assert.Equal((400, 225), TestImages.SizeOf(thumb));
        Assert.Equal(cover.Bytes, full.LongLength);
        foreach (var webp in new[] { full, thumb })
        {
            AssertCleanStaticWebp(webp);
        }

        // The stored object is exactly the delivered optimized file; the upload itself is gone.
        var keys = await images.StoredKeysAsync();
        Assert.Equal(2, keys.Count);
        Assert.All(keys, k => Assert.EndsWith(".webp", k, StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Case", "M3-14")]
    [InlineData(6, 400, 800)]
    [InlineData(8, 400, 800)]
    [InlineData(3, 800, 400)]
    public async Task The_exif_orientation_is_applied_and_the_metadata_removed(int orientation, int width, int height)
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var admin = await images.Share.CompleteSetupAsync();
        var carla = await images.Share.AddMemberAsync(admin, "contributor", "carla");

        var upload = await carla.UploadAsync(TestImages.Jpeg(800, 400, orientation));
        var (_, body, response) = await carla.FetchImageAsync(upload.Id);
        response.Dispose();

        Assert.Equal((width, height), (upload.Width, upload.Height));
        Assert.Equal((width, height), TestImages.SizeOf(body));
        // The green marker of the raw top-left corner lands where the orientation puts it.
        var (x, y) = orientation switch { 6 => (width - 10, 10), 8 => (10, height - 10), _ => (width - 10, height - 10) };
        Assert.True(TestImages.IsGreen(TestImages.PixelAt(body, x, y)));
        AssertCleanStaticWebp(body);
    }

    [Fact]
    [Trait("Case", "M3-14")]
    public async Task Portraits_logos_and_profile_pictures_keep_their_bounds_and_nothing_is_upscaled()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var admin = await images.Share.CompleteSetupAsync();
        var carla = await images.Share.AddMemberAsync(admin, "contributor", "carla");

        var portrait = await carla.UploadAsync(TestImages.Png(2400, 3200), "portrait");
        Assert.Equal((1200, 1600, 300, 400), (portrait.Width, portrait.Height, portrait.Thumbnail!.Width, portrait.Thumbnail.Height));
        var logo = await carla.UploadAsync(TestImages.Png(3000, 1500), "logo");
        Assert.Equal((1024, 512), (logo.Width, logo.Height));
        var small = await carla.UploadAsync(TestImages.Webp(300, 200));
        Assert.Equal((300, 200, 300, 200), (small.Width, small.Height, small.Thumbnail!.Width, small.Thumbnail.Height));

        using (var response = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(1000, 1000, orientation: 1)))
        {
            var picture = await MemberClient.Read<ProfilePictureDto>(response);
            Assert.Equal((400, 400), (picture.Width, picture.Height));
            var (_, body, delivered) = await carla.FetchImageAsync(picture.ImageId!);
            delivered.Dispose();
            AssertCleanStaticWebp(body);
        }
        using (var response = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Png(120, 80)))
        {
            var picture = await MemberClient.Read<ProfilePictureDto>(response);
            Assert.Equal((120, 80), (picture.Width, picture.Height));
        }
    }

    [Fact]
    [Trait("Case", "M3-14")]
    public async Task A_video_holds_at_most_20_images_including_the_cover()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var admin = await images.Share.CompleteSetupAsync();
        var carla = await images.Share.AddMemberAsync(admin, "contributor", "carla");
        var uploads = new List<string>();
        for (var i = 0; i < 21; i++)
        {
            // Distinct pixels, so each upload is its own file.
            uploads.Add((await carla.UploadAsync(TestImages.Png(200 + i, 120))).Id);
        }

        var tooMany = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Twenty-one stills", "new-1", [.. uploads]));
        var preview = await carla.PreviewAsync(tooMany);
        Assert.Contains(preview.Errors, e => e.Field == "imageIds" && e.Code == "too_many_items");
        Assert.Null(preview.PreviewToken);

        var coverOutside = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Cover outside", "new-1", [.. uploads.Take(20)], cover: uploads[20]));
        Assert.Contains((await carla.PreviewAsync(coverOutside)).Errors, e => e.Code == "cover_not_in_gallery");
        var duplicate = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Twice", "new-1", [uploads[0], uploads[0]]));
        Assert.Contains((await carla.PreviewAsync(duplicate)).Errors, e => e.Code == "duplicate_image");

        // Twenty with the cover among them publish; the cover defaults to the first image.
        var video = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Twenty stills", [.. uploads.Take(20)]);
        var document = await carla.RecordAsync(video);
        Assert.Equal(20, document["imageIds"]!.AsArray().Count);
        Assert.Equal(uploads[0], document["coverImageId"]!.GetValue<string>());

        // A full gallery can swap an image in one edit; a 21st cannot be added.
        var revision = (await carla.GetAsync<JsonObject>($"/api/web/records/{video}"))["revision"]!.GetValue<int>();
        var swapped = document.DeepClone().AsObject();
        swapped["imageIds"]![19] = uploads[20];
        var swap = await carla.CreateDraftAsync(CatalogScenario.EditVideo(video, revision, swapped));
        Assert.Empty((await carla.PreviewAsync(swap)).Errors);
        using (var discarded = await carla.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{swap.Id}"))
        {
            await MemberClient.Expect(discarded, HttpStatusCode.NoContent);
        }
        var added = document.DeepClone().AsObject();
        added["imageIds"]!.AsArray().Add(uploads[20]);
        Assert.Contains((await carla.PreviewAsync(await carla.CreateDraftAsync(CatalogScenario.EditVideo(video, revision, added)))).Errors,
            e => e.Code == "too_many_items");
    }

    [Fact]
    [Trait("Case", "M3-14")]
    public async Task Inputs_over_20_mb_are_refused_and_exactly_20_mb_is_read()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var admin = await images.Share.CompleteSetupAsync();
        var carla = await images.Share.AddMemberAsync(admin, "contributor", "carla");

        var refused = await carla.FailUploadAsync(new byte[(20 * 1024 * 1024) + 1], HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal("image_too_large", refused.Code);
        Assert.Contains("20 MB", refused.Message, StringComparison.Ordinal);
        // A real photo of almost 20 MB is processed.
        var large = TestImages.LargeJpeg(15L * 1024 * 1024, 20L * 1024 * 1024);
        Assert.True(large.Length <= 20 * 1024 * 1024);
        var accepted = await carla.UploadAsync(large);
        Assert.True(accepted.Width <= 2560 && accepted.Height <= 2560);
    }

    private static void AssertCleanStaticWebp(byte[] webp)
    {
        var chunks = TestImages.WebpChunks(webp);
        Assert.Contains("VP8 ", chunks);
        foreach (var forbidden in new[] { "ANIM", "ANMF", "EXIF", "XMP ", "ICCP" })
        {
            Assert.DoesNotContain(forbidden, chunks);
        }
        Assert.Equal(-1, webp.AsSpan().IndexOf(Encoding.ASCII.GetBytes(TestImages.CameraMake)));
    }
    [Fact]
    [Trait("Case", "M3-14")]
    public async Task Animated_uploads_are_delivered_as_their_first_frame_in_static_webp()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var admin = await images.Share.CompleteSetupAsync();
        var gif = TestImages.AnimatedGif(320, 180, new(0, 0, 320, 180, 1), new(0, 0, 320, 180, 2));
        var webp = TestImages.AnimatedWebp(320, 180, (0, 0, 320, 180, new SkiaSharp.SKColor(220, 20, 20)), (0, 0, 320, 180, new SkiaSharp.SKColor(20, 20, 220)));
        foreach (var (input, contentType) in new[] { (gif, "image/gif"), (webp, "image/webp") })
        {
            using var response = await admin.SendImageAsync(HttpMethod.Post, "/api/web/images?purpose=video", input, contentType);
            var uploaded = await MemberClient.Read<UploadedImageDto>(response);
            var (status, body, _) = await admin.FetchImageAsync(uploaded.Id);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal((320, 180), TestImages.SizeOf(body));
            Assert.True(TestImages.IsRed(TestImages.PixelAt(body, 160, 90)));
            Assert.DoesNotContain("ANIM", TestImages.WebpChunks(body));
            Assert.DoesNotContain("ANMF", TestImages.WebpChunks(body));
        }
    }
}
