using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Contributions;
using Metashare.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The seams between the image strand and the other M3 strands, with the storage container: share requirements for
/// artwork and the artwork switch (M3-16), one proposal that carries external ID claims, hash evidence, a linked new
/// record, and images (M3-15), and final account deletion of a member with a profile picture (M3-16, M2-07).
/// </summary>
public sealed class M3ImageIntegrationTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-16")]
    public async Task An_artwork_requirement_blocks_switching_artwork_off_and_cannot_be_set_while_artwork_is_off()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        // With artwork on, a cover can be required, and new videos need one.
        await admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("coverImageId") });
        var missing = await carla.PreviewAsync(await carla.CreateDraftAsync(CatalogScenario.NewVideo("No cover yet")));
        Assert.Contains(missing.Errors, e => e.Code == "requirement_missing" && e.Field == "coverImageId");

        // The requirement blocks the switch, and the preview names it.
        var preview = await admin.GetAsync<JsonObject>("/api/web/admin/artwork/disable-preview");
        Assert.False(preview["canDisable"]!.GetValue<bool>());
        Assert.Equal("requirements.video.coverImageId", preview["blockingRequirements"]!.AsArray().Single()!["key"]!.GetValue<string>());
        using (var refused = await admin.PatchSettingsAsync(new() { ["artwork.enabled"] = false }))
        {
            Assert.Contains((await MemberClient.ReadError(refused, HttpStatusCode.UnprocessableEntity)).Fields!, f => f.Code == "artwork_required");
        }
        Assert.True((await admin.StorageStatusAsync()).ArtworkEnabled);

        // Resolving the requirement first allows the switch.
        await admin.SetRequirementsAsync([]);
        Assert.True((await admin.GetAsync<JsonObject>("/api/web/admin/artwork/disable-preview"))["canDisable"]!.GetValue<bool>());
        await admin.SetArtworkAsync(false);

        // While artwork is off, no image field can be required: not by the requirements endpoint, its preview, or a
        // profile publication that carries requirements.
        var options = await admin.GetAsync<JsonObject>(ProfileScenario.RequirementsPath);
        var cover = options["types"]!.AsArray().Single(t => t!["recordType"]!.GetValue<string>() == "video")!["fields"]!.AsArray()
            .Single(f => f!["field"]!.GetValue<string>() == "coverImageId")!;
        Assert.False(cover["available"]!.GetValue<bool>());
        foreach (var (type, field) in new[] { ("video", "coverImageId"), ("video", "imageIds"), ("person", "portraitImageId"), ("studio", "logoImageId") })
        {
            var requirements = new JsonObject { [type] = new JsonArray(field) };
            using var put = await admin.SendAsync(HttpMethod.Put, ProfileScenario.RequirementsPath, new { requirements });
            var error = await MemberClient.ReadError(put, HttpStatusCode.UnprocessableEntity);
            Assert.Contains(error.Fields!, f => f.Field == $"requirements.{type}[0]" && f.Code == "artwork_disabled");
            var dryRun = await admin.PostAsync<JsonObject>($"{ProfileScenario.RequirementsPath}/preview", new { requirements });
            Assert.Contains(ProfileScenario.Errors(dryRun), e => e == ($"{type}[0]", "artwork_disabled"));
        }
        var draft = await admin.StartProfileDraftAsync("customize");
        var profilePreview = await admin.PreviewProfileAsync(ProfileScenario.Version(draft), new JsonObject { ["video"] = new JsonArray("coverImageId") });
        Assert.Contains(ProfileScenario.Errors(profilePreview), e => e == ("requirements.video[0]", "artwork_disabled"));
        Assert.Null(profilePreview["previewToken"]);
        (await admin.SendAsync(HttpMethod.Delete, $"{ProfileScenario.DraftPath}?version={ProfileScenario.Version(draft)}")).Dispose();

        // Other requirements stay possible, and turning artwork on again allows image requirements.
        await admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds") });
        await admin.SetArtworkAsync(true);
        var view = await admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds", "coverImageId") });
        Assert.Equal(["studioIds", "coverImageId"], view["requirements"]!["video"]!.AsArray().Select(f => f!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task A_proposal_with_claims_hash_evidence_a_linked_studio_and_images_publishes_all_or_nothing_and_rejection_releases_everything()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var (admin, carla, rhea) = (world.Admin, world.Carla, world.Reader);
        var carlaId = await admin.MemberIdAsync("carla");

        var cover = await carla.UploadAsync(TestImages.Jpeg(1920, 1080));
        var logo = await carla.UploadAsync(TestImages.Png(600, 300), "logo");
        var hash = HashScenario.Hash(9601);
        object[] Proposal(string title, string studio, string imdb, string coverId, string logoId, string oshash) =>
        [
            M2Scenario.Create("st", "studio", new { name = studio, logoImageId = logoId }),
            M2Scenario.Create("v", "video", new { title, studioIds = new[] { "st" }, externalId1 = imdb, imageIds = new[] { coverId }, coverImageId = coverId },
                versions: new[] { new { oshash, label = "1080p" } }),
        ];
        var submission = await carla.SubmitForReviewAsync(Proposal("Tide tables", "Pier Studio", "tt0100001", cover.Id, logo.Id, hash));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{submission}'"));
        Assert.True(await UsageAsync(share, carlaId) > 0);

        // A hidden logo fails the publication checks at approval: nothing of the proposal goes live.
        await admin.SetVisibilityAsync(logo.Id, hidden: true);
        using (var failed = await admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submission}/approve", new { revision = 1 }))
        {
            Assert.False(failed.IsSuccessStatusCode);
            Assert.Contains("image_hidden", await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM image_references WHERE holder_kind IN ('record', 'revision')"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM hash_associations"));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{submission}'"));
        Assert.Equal("pending", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{submission}'"));

        // Revealed again, the whole proposal publishes together: the records, the link, the claim, the version, and
        // both images.
        await admin.SetVisibilityAsync(logo.Id, hidden: false, reason: null);
        var decision = await admin.ApproveAsync(submission, 1);
        var (videoId, studioId) = (decision.RecordIds!["v"], decision.RecordIds!["st"]);
        var video = await rhea.RecordAsync(videoId);
        Assert.Equal((cover.Id, studioId, "tt0100001"), (video["coverImageId"]!.GetValue<string>(), video["studioIds"]![0]!.GetValue<string>(), video["externalId1"]!.GetValue<string>()));
        Assert.Equal(logo.Id, (await rhea.RecordAsync(studioId))["logoImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(cover.Id));
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(logo.Id));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{videoId}' AND external_id = 'tt0100001'"));
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{submission}'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE video_id = '{videoId}' AND state = 'live'"));
        Assert.Equal(0L, await UsageAsync(share, carlaId));

        // A second proposal of the same shape is rejected: its claim, its hash, and its image budget are released.
        var cover2 = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var logo2 = await carla.UploadAsync(TestImages.Png(500, 500), "logo");
        var second = await carla.SubmitForReviewAsync(Proposal("Ebb and flow", "Jetty Films", "tt0100002", cover2.Id, logo2.Id, HashScenario.Hash(9602)));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{second}'"));
        // The fresh uploads' holds end after a day; afterwards only the pending submission keeps them in the budget.
        await share.AdvanceAsync(TimeSpan.FromHours(25), admin, carla, rhea);
        Assert.True(await UsageAsync(share, carlaId) > 0);
        await admin.RejectAsync(second, 1);
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{second}' OR external_id = 'tt0100002'"));
        Assert.Equal(0L, await UsageAsync(share, carlaId));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE hash = '{HashScenario.Hash(9602)}' AND state = 'live'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE state = 'published' AND type = 'video'"));
        // The same external ID can now be claimed by another proposal.
        var again = await world.Cleo.PreviewAsync(await world.Cleo.CreateDraftAsync(
            M2Scenario.Create("v", "video", new { title = "Ebb and flow", externalId1 = "tt0100002" })));
        Assert.DoesNotContain(again.Errors, e => e.Code is "external_id_pending" or "external_id_taken");
    }

    [Fact]
    [Trait("Case", "M3-16")]
    [Trait("Case", "M2-07")]
    public async Task Final_account_deletion_removes_the_profile_picture_from_storage_at_once()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        await admin.SetSettingAsync("accounts.deletion_grace_days", 0);
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        using (var picture = await cass.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(640, 640)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }
        var pictureId = (await cass.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;
        var sha = (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT file_sha256 FROM image_uses WHERE id = '{pictureId}'"))!;
        // A catalog image of the same member that a published record uses stays.
        var cover = await cass.UploadAsync(TestImages.Png(800, 450));
        var video = await ImageScenario.PublishVideoWithImagesAsync(cass, admin, "Lantern harbour", cover.Id);
        Assert.Contains(await images.StoredKeysAsync(), k => k.Contains(sha, StringComparison.Ordinal));

        await cass.PostAsync<JsonObject>("/api/web/account/deletion", new { currentPassword = TestShare.PasswordFor("cass"), confirm = true });

        // The purge is due at once, without the 30-day delay of other files: the next worker run removes it.
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE holder_kind = 'profile'"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_uses WHERE id = '{pictureId}'"));
        await share.RunDueActionsAsync();
        Assert.DoesNotContain(await images.StoredKeysAsync(), k => k.Contains(sha, StringComparison.Ordinal));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_files WHERE sha256 = '{sha}'"));
        Assert.Equal(HttpStatusCode.NotFound, await admin.ImageStatusAsync(pictureId));

        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        Assert.Equal(cover.Id, (await reader.RecordAsync(video))["coverImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await reader.ImageStatusAsync(cover.Id));
    }

    private static async Task<long> UsageAsync(TestShare share, Guid memberId)
    {
        await using var scope = share.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UnpublishedImageUsage>().UsageAsync(memberId, CancellationToken.None);
    }
}
