using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-15 through the web endpoints: browse lists, the home page, and link search name the cover, portrait, or logo of
/// each record so lists can show thumbnails, and member references in attribution, submissions, comments, and review
/// views name the member's profile picture. Both stay null while the setting is off, without an image, for a hidden
/// use, and for a deleted member.
/// </summary>
public sealed class M3ImageReferenceTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private static async Task SetAsync(MemberClient admin, string key, bool value)
    {
        using var response = await admin.PatchSettingsAsync(new() { [key] = value });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    private static string? Field(JsonNode? item, string name) => item?[name]?.GetValue<string>();

    private static JsonNode Item(JsonObject page, string id) =>
        page["items"]!.AsArray().Single(i => i!["id"]!.GetValue<string>() == id)!;

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Lists_and_link_search_name_the_visible_cover_portrait_or_logo_of_each_record()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        await SetAsync(world.Admin, "artwork.enabled", true);
        var cover = await world.Carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var portrait = await world.Carla.UploadAsync(TestImages.Jpeg(600, 800), "portrait");
        var logo = await world.Carla.UploadAsync(TestImages.Png(400, 200), "logo");
        var submitted = await world.Carla.SubmitForReviewAsync(
            ImageScenario.VideoWithImages("Harbour lights", "v", [cover.Id], cover.Id),
            M2Scenario.Create("p", "person", new { name = "Ione Harbour", portraitImageId = portrait.Id }),
            M2Scenario.Create("s", "studio", new { name = "Harbour Reels", logoImageId = logo.Id }));
        var ids = (await world.Admin.ApproveAsync(submitted, 1)).RecordIds!;
        var bare = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Harbour fog" }),
            M2Scenario.Create("p", "person", new { name = "Ira Harbour" }),
            M2Scenario.Create("s", "studio", new { name = "Harbour Works" }),
            M2Scenario.Create("t", "tag", new { name = "Harbours" }));

        // Browse lists: the image of the list's type, null (left out, like every null of the web API) without one.
        var videos = await world.Reader.GetAsync<JsonObject>("/api/web/catalog/videos");
        Assert.Equal(cover.Id, Field(Item(videos, ids["v"]), "coverImageId"));
        Assert.Null(Field(Item(videos, bare["v"]), "coverImageId"));
        var people = await world.Reader.GetAsync<JsonObject>("/api/web/catalog/people");
        Assert.Equal((portrait.Id, null), (Field(Item(people, ids["p"]), "portraitImageId"), Field(Item(people, bare["p"]), "portraitImageId")));
        var studios = await world.Reader.GetAsync<JsonObject>("/api/web/catalog/studios");
        Assert.Equal((logo.Id, null), (Field(Item(studios, ids["s"]), "logoImageId"), Field(Item(studios, bare["s"]), "logoImageId")));
        var tags = await world.Reader.GetAsync<JsonObject>("/api/web/catalog/tags");
        Assert.Equal(["id", "name"], Item(tags, bare["t"]).AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        // Search results and the home page's recent videos carry the same field.
        Assert.Equal(cover.Id, Field(Item(await world.Reader.GetAsync<JsonObject>("/api/web/catalog/videos?q=lights"), ids["v"]), "coverImageId"));
        var recent = (await world.Reader.GetAsync<JsonObject>("/api/web/home"))["recentlyAdded"]!.AsArray();
        Assert.Equal(cover.Id, Field(recent.Single(v => v!["id"]!.GetValue<string>() == ids["v"]), "coverImageId"));

        // Link search: the field of the candidate's type, left out without an image.
        async Task<JsonObject> SearchAsync(string type) => await world.Carla.GetAsync<JsonObject>($"/api/web/records/search?type={type}&q=harbour");
        Assert.Equal(cover.Id, Field(Item(await SearchAsync("video"), ids["v"]), "coverImageId"));
        Assert.Null(Field(Item(await SearchAsync("video"), bare["v"]), "coverImageId"));
        Assert.Equal(portrait.Id, Field(Item(await SearchAsync("person"), ids["p"]), "portraitImageId"));
        var studioCandidate = Item(await SearchAsync("studio"), ids["s"]);
        Assert.Equal((logo.Id, null, null), (Field(studioCandidate, "logoImageId"), Field(studioCandidate, "coverImageId"), Field(studioCandidate, "portraitImageId")));

        // A hidden use never appears, for readers and reviewers alike.
        await world.Admin.SetVisibilityAsync(portrait.Id, hidden: true);
        Assert.Null(Field(Item(await world.Reader.GetAsync<JsonObject>("/api/web/catalog/people"), ids["p"]), "portraitImageId"));
        Assert.Null(Field(Item(await world.Admin.GetAsync<JsonObject>("/api/web/catalog/people"), ids["p"]), "portraitImageId"));
        Assert.Null(Field(Item(await SearchAsync("person"), ids["p"]), "portraitImageId"));
        Assert.Equal(logo.Id, Field(Item(await world.Reader.GetAsync<JsonObject>("/api/web/catalog/studios"), ids["s"]), "logoImageId"));

        // While artwork is switched off, no list names any image.
        await world.Admin.SetArtworkAsync(false);
        Assert.Null(Field(Item(await world.Reader.GetAsync<JsonObject>("/api/web/catalog/videos"), ids["v"]), "coverImageId"));
        Assert.Null(Field(Item(await world.Reader.GetAsync<JsonObject>("/api/web/catalog/studios"), ids["s"]), "logoImageId"));
        Assert.Null(Field(Item(await SearchAsync("video"), ids["v"]), "coverImageId"));
        Assert.Null(Field((await world.Reader.GetAsync<JsonObject>("/api/web/home"))["recentlyAdded"]!.AsArray()
            .Single(v => v!["id"]!.GetValue<string>() == ids["v"]), "coverImageId"));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Member_references_name_the_profile_picture_unless_pictures_are_off_hidden_missing_or_the_member_is_deleted()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        await SetAsync(world.Admin, "profiles.pictures_enabled", true);
        using (var response = await world.Carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(600, 600)))
        {
            await MemberClient.Expect(response, HttpStatusCode.OK);
        }
        var carlaPicture = (await world.Carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;
        string adminPicture;
        using (var response = await world.Admin.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(500, 500)))
        {
            adminPicture = (await MemberClient.Read<ProfilePictureDto>(response)).ImageId!;
        }

        // Carla's proposal, approved by the Administrator with a comment thread on the way.
        var submissionId = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Pier at noon" }));
        await world.Admin.PostAsync<JsonObject>($"/api/web/review/submissions/{submissionId}/comments", new { body = "Looks right." });
        await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/submissions/{submissionId}/comments", new { body = "Thanks." });
        var queued = (await world.Admin.GetAsync<JsonObject>("/api/web/review/submissions"))["items"]!.AsArray()
            .Single(i => i!["id"]!.GetValue<Guid>() == submissionId)!;
        Assert.Equal(("carla", carlaPicture), (Field(queued["author"], "username"), Field(queued["author"], "pictureImageId")));
        var videoId = (await world.Admin.ApproveAsync(submissionId, 1)).RecordIds!["v"];

        async Task<(string? Author, string? Reviewer, string? Commenter, string? Decider)> PicturesAsync()
        {
            var attribution = (await world.Reader.GetAsync<JsonObject>($"/api/web/records/{videoId}"))["attribution"]!;
            var comments = (await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/submissions/{submissionId}/comments"))["items"]!.AsArray();
            var own = await world.Carla.OwnAsync(submissionId);
            return (Field(attribution["author"], "pictureImageId"), Field(attribution["reviewer"], "pictureImageId"),
                Field(comments.Single(c => Field(c!["author"], "username") == "carla")!["author"], "pictureImageId"),
                Field(own["decision"]!["reviewer"], "pictureImageId"));
        }

        // The Administrators' member list and member detail name the same picture under the same rules.
        var carlaId = await world.Admin.MemberIdAsync("carla");
        async Task<(string? Listed, string? Detail)> AdminPicturesAsync()
        {
            var list = (await world.Admin.GetAsync<JsonObject>("/api/web/admin/members?query=carla"))["items"]!.AsArray();
            var detail = await world.Admin.GetAsync<JsonObject>($"/api/web/admin/members/{carlaId}");
            return (Field(list.Single(i => Field(i, "username") == "carla"), "pictureImageId"), Field(detail, "pictureImageId"));
        }

        Assert.Equal((carlaPicture, adminPicture, carlaPicture, adminPicture), await PicturesAsync());
        Assert.Equal((carlaPicture, carlaPicture), await AdminPicturesAsync());
        var history = (await world.Reader.GetAsync<JsonObject>($"/api/web/records/{videoId}/history"))["entries"]!.AsArray();
        Assert.Equal(carlaPicture, Field(history.Single()!["author"], "pictureImageId"));
        // A member without a picture has none.
        var cleoSubmission = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("w", "video", new { title = "Pier at dusk" }));
        var cleoAuthor = (await world.Admin.GetAsync<JsonObject>($"/api/web/review/submissions/{cleoSubmission}"))["author"]!.AsObject();
        Assert.Equal(("cleo", null), (Field(cleoAuthor, "username"), Field(cleoAuthor, "pictureImageId")));

        // A hidden picture disappears from every reference; the other member's picture stays.
        await world.Admin.SetVisibilityAsync(carlaPicture, hidden: true, reason: "Offensive picture.");
        Assert.Equal((null, adminPicture, null, adminPicture), await PicturesAsync());
        Assert.Equal((null, null), await AdminPicturesAsync());
        await world.Admin.SetVisibilityAsync(carlaPicture, hidden: false, reason: "Reviewed again.");
        Assert.Equal((carlaPicture, adminPicture, carlaPicture, adminPicture), await PicturesAsync());

        // Switched off, no reference names a picture.
        await SetAsync(world.Admin, "profiles.pictures_enabled", false);
        Assert.Equal((null, null, null, null), await PicturesAsync());
        Assert.Equal((null, null), await AdminPicturesAsync());
        await SetAsync(world.Admin, "profiles.pictures_enabled", true);

        // A deleted member shows as Deleted User without a picture.
        await world.Carla.RequestDeletionAsync();
        await share.AdvanceAsync(TimeSpan.FromDays(15), world.Admin, world.Reader);
        await share.RunDueActionsAsync();
        var attribution = (await world.Reader.GetAsync<JsonObject>($"/api/web/records/{videoId}"))["attribution"]!;
        Assert.Equal(("Deleted User", null, adminPicture), (Field(attribution["author"], "username"), Field(attribution["author"], "pictureImageId"),
            Field(attribution["reviewer"], "pictureImageId")));
    }
}
