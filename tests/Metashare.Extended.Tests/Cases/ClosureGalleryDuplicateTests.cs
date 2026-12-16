using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Gallery duplicates are flagged in a reopened draft too (vision 902; reconciliation item 11): the editor asks which
/// images of its gallery hold the same stored file, and only images the member may view count.
/// </summary>
public sealed class ClosureGalleryDuplicateTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private sealed record DuplicatesDto(string[][] Groups);

    [Fact]
    [Trait("Case", "M3-14")]
    public async Task The_same_picture_uploaded_twice_is_reported_as_a_duplicate_to_its_author_only()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var dana = await share.AddMemberAsync(admin, "contributor", "dana");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var picture = TestImages.Jpeg(1280, 720);
        var first = await carla.UploadAsync(picture);
        var other = await carla.UploadAsync(TestImages.Jpeg(1024, 576));
        var again = await carla.UploadAsync(picture);
        Assert.NotEqual(first.Id, again.Id);

        // The draft is saved and reopened later: the editor no longer knows which file each upload came from.
        var draft = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Harbor at dawn", "new-1", [first.Id, other.Id, again.Id]));
        Assert.NotEqual(Guid.Empty, draft.Id);
        var ids = $"{first.Id},{other.Id},{again.Id}";
        var found = await carla.GetAsync<DuplicatesDto>($"/api/web/images/duplicates?ids={ids}");
        Assert.Equal([first.Id, again.Id], Assert.Single(found.Groups));

        // Another member learns nothing about images they cannot see, and a reader cannot ask.
        Assert.Empty((await dana.GetAsync<DuplicatesDto>($"/api/web/images/duplicates?ids={ids}")).Groups);
        Assert.Equal(HttpStatusCode.Forbidden, (await rhea.Http.GetAsync($"/api/web/images/duplicates?ids={ids}")).StatusCode);
        var invalid = await carla.FailAsync(HttpMethod.Get, "/api/web/images/duplicates?ids=not-an-id,x", null, HttpStatusCode.UnprocessableEntity);
        Assert.Contains(invalid.Fields!, f => f.Field == "ids" && f.Code == "invalid_value");

        // Once published, the record's images still flag for anyone who edits it.
        var still = TestImages.Png(900, 600);
        var adminImages = new[] { (await admin.UploadAsync(still)).Id, (await admin.UploadAsync(still)).Id };
        var published = await admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("Night ferry", "v", adminImages));
        var record = await dana.RecordAsync(published["v"]);
        var shown = record["imageIds"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        Assert.Equal(shown, Assert.Single((await dana.GetAsync<DuplicatesDto>($"/api/web/images/duplicates?ids={string.Join(',', shown)}")).Groups));
    }
}
