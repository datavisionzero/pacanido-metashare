using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-08, community profiles with object storage: the profile page shows the member's optional picture, and where the
/// member is credited the username and picture stay when community profiles are switched off.
/// </summary>
public sealed class M5ProfilePictureTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M5-08")]
    public async Task The_profile_shows_the_picture_and_credits_keep_username_and_picture_when_profiles_are_off()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetSettingAsync("profiles.pictures_enabled", true);

        using var response = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(600, 600));
        var picture = (await MemberClient.Read<ProfilePictureDto>(response)).ImageId!;
        Assert.Equal(picture, (await rhea.GetAsync<JsonObject>("/api/web/members/carla/profile"))["pictureImageId"]!.GetValue<string>());

        // Carla is credited as the author in the review queue, with her picture.
        await carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Harbor Lights" }));
        async Task<(string, string?)> Author()
        {
            var item = (await mona.GetAsync<JsonObject>("/api/web/review/submissions"))["items"]!.AsArray().Single()!;
            return (item["author"]!["username"]!.GetValue<string>(), item["author"]!["pictureImageId"]?.GetValue<string>());
        }
        Assert.Equal(("carla", picture), await Author());

        // With community profiles off, the page is gone, but the credit keeps the username and the picture.
        await admin.SetSettingAsync("profiles.community_enabled", false);
        Assert.Equal("profiles_disabled", (await rhea.FailAsync(HttpMethod.Get, "/api/web/members/carla/profile", null, HttpStatusCode.NotFound)).Code);
        Assert.Equal(("carla", picture), await Author());

        // A hidden picture disappears from the credit as well.
        await admin.SetVisibilityAsync(picture, hidden: true, reason: "Offensive picture.");
        Assert.Equal(("carla", null), await Author());
    }
}
