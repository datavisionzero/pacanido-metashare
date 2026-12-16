using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Images across record history with the storage container: merging published duplicates with overlapping galleries
/// within the 20-image limit as the reviewer chooses (M3-13), restoring a revision whose artwork a reviewer hid (M3-12),
/// and archive retention releasing the images of a deleted record while images other records use stay (M3-11).
/// </summary>
public sealed class M3ImageHistoryTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private const string Merges = "/api/web/review/merges";

    private static string History(string id) => $"/api/web/records/{id}/history";

    private static Task<JsonObject> PreviewMergeAsync(MemberClient member, string survivorId, string retiredId, object? choices = null) =>
        member.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId, retiredId, choices });

    private static async Task<JsonObject> MergeAsync(MemberClient member, string survivorId, string retiredId, object? choices = null)
    {
        var preview = await PreviewMergeAsync(member, survivorId, retiredId, choices);
        Assert.True(preview["previewToken"] is not null, preview.ToJsonString());
        return await M2Scenario.ReadCreatedAsync<JsonObject>(await member.SendAsync(HttpMethod.Post, Merges, new
        {
            survivorId,
            retiredId,
            choices,
            reason = "Both records describe the same work.",
            previewToken = preview["previewToken"]!.GetValue<string>(),
        }));
    }

    private static Task<string?> DocumentFieldAsync(TestShare share, string recordId, string field) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document->>'{field}' FROM records WHERE id = '{recordId}'");

    private static async Task<string[]> GalleryAsync(TestShare share, string recordId) =>
        [.. JsonNode.Parse((await DocumentFieldAsync(share, recordId, "imageIds"))!)!.AsArray().Select(i => i!.GetValue<string>())];

    private static Task<string?> FileOfAsync(TestShare share, string imageId) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT file_sha256 FROM image_uses WHERE id = '{imageId}'");

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Merging_videos_with_overlapping_galleries_keeps_the_chosen_images_within_the_limit_and_moves_hidden_uses_hidden()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var uploaded = new List<string>();
        for (var i = 0; i < 24; i++)
        {
            uploaded.Add((await world.Admin.UploadAsync(TestImages.Png(320 + i, 180))).Id);
        }
        // a shows images 0 to 11, b shows 12 to 23: together they hold 24, more than the 20 allowed. Each published record
        // has its own uses (decision record 0017, proposed decision 6), so the galleries never share an image ID.
        var ids = await world.Admin.PublishDirectlyAsync(
            ImageScenario.VideoWithImages("Harbour at dawn", "a", [.. uploaded.Take(12)], uploaded[0]),
            ImageScenario.VideoWithImages("The harbour at dawn", "b", [.. uploaded.Skip(12)], uploaded[20]));
        var (a, b) = (ids["a"], ids["b"]);
        await moderator.SetVisibilityAsync(uploaded[22], hidden: true);

        // Without choices the merge needs the cover and the images to keep.
        var open = await PreviewMergeAsync(moderator, a, b);
        Assert.Null(open["previewToken"]);
        var unresolved = open["unresolved"]!.AsArray().Select(i => (i!["code"]!.GetValue<string>(), i["field"]!.GetValue<string>())).ToList();
        Assert.Contains(("keep_required", "choices.keep.imageIds"), unresolved);
        Assert.Contains(("choice_required", "choices.fields.coverImageId"), unresolved);
        var gallery = open["fields"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "imageIds")!;
        Assert.Equal((24, 20), (gallery["result"]!.AsArray().Count, gallery["maxItems"]!.GetValue<int>()));

        // Too many kept images are refused; 20 chosen images, including the hidden one and b's cover, merge.
        var tooMany = await PreviewMergeAsync(moderator, a, b, new { fields = new { coverImageId = "retired" }, keep = new { imageIds = uploaded } });
        Assert.Contains(tooMany["unresolved"]!.AsArray(), i => i!["code"]!.GetValue<string>() == "invalid_choice");
        string[] kept = [.. uploaded.Take(16), .. uploaded.Skip(20)];
        var choices = new { fields = new { coverImageId = "retired" }, keep = new { imageIds = kept } };
        await MergeAsync(moderator, a, b, choices);

        Assert.Equal(kept, await GalleryAsync(share, a));
        Assert.Equal(uploaded[20], await DocumentFieldAsync(share, a, "coverImageId"));
        var read = await world.Reader.RecordAsync(a);
        Assert.Equal(uploaded[20], read["coverImageId"]!.GetValue<string>());
        Assert.Equal(19, read["imageIds"]!.AsArray().Count);
        Assert.Equal(HttpStatusCode.OK, await world.Reader.ImageStatusAsync(uploaded[20]));
        Assert.Equal(HttpStatusCode.NotFound, await world.Reader.ImageStatusAsync(uploaded[22]));
        Assert.True((await moderator.SetVisibilityAsync(uploaded[22], hidden: false, reason: null))["hidden"]!.GetValue<bool>() is false);
        Assert.Equal(HttpStatusCode.OK, await world.Reader.ImageStatusAsync(uploaded[22]));

        // The retired record no longer holds artwork; the images it alone showed stay only in its retained history.
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE holder_kind = 'record' AND record_id = '{b}'"));
        Assert.Equal(20L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE holder_kind = 'record' AND record_id = '{a}'"));
        foreach (var dropped in uploaded.Skip(16).Take(4))
        {
            Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE use_id = '{dropped}' AND holder_kind = 'record'"));
            Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE use_id = '{dropped}' AND holder_kind = 'revision' AND record_id = '{b}'"));
        }
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Two_uses_of_one_stored_file_merge_as_one_picture()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var pier = (await world.Admin.UploadAsync(TestImages.Png(330, 180))).Id;
        var gull = (await world.Admin.UploadAsync(TestImages.Png(340, 180))).Id;
        var dune = (await world.Admin.UploadAsync(TestImages.Png(350, 180))).Id;
        var logo = (await world.Admin.UploadAsync(TestImages.Png(400, 200), "logo")).Id;
        // One proposal publishes each upload as its own use per record (decision record 0017, proposed decision 6): both
        // videos show the gull as their cover, and both studios show the same logo, under different image IDs.
        var ids = await world.Admin.PublishDirectlyAsync(
            ImageScenario.VideoWithImages("Harbour at dawn", "a", [pier, gull], gull),
            ImageScenario.VideoWithImages("The harbour at dawn", "b", [gull, dune], gull),
            M2Scenario.Create("sa", "studio", new { name = "Gull Island Films", logoImageId = logo }),
            M2Scenario.Create("sb", "studio", new { name = "Gull Island", logoImageId = logo }));
        var (a, b) = (ids["a"], ids["b"]);
        var aGallery = await GalleryAsync(share, a);
        var bGallery = await GalleryAsync(share, b);
        Assert.NotEqual(aGallery[1], bGallery[0]);
        Assert.Equal(await FileOfAsync(share, aGallery[1]), await FileOfAsync(share, bGallery[0]));

        // The preview combines distinct pictures: three, not four, and the same cover is no conflict.
        var preview = await PreviewMergeAsync(moderator, a, b);
        Assert.Empty(preview["unresolved"]!.AsArray());
        JsonNode Field(JsonObject plan, string name) => plan["fields"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == name)!;
        Assert.Equal([aGallery[0], aGallery[1], bGallery[1]], Field(preview, "imageIds")["result"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal([bGallery[1]], Field(preview, "imageIds")["added"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal("same", Field(preview, "coverImageId")["status"]!.GetValue<string>());
        await MergeAsync(moderator, a, b);
        Assert.Equal([aGallery[0], aGallery[1], bGallery[1]], await GalleryAsync(share, a));
        Assert.Equal(aGallery[1], await DocumentFieldAsync(share, a, "coverImageId"));
        Assert.Equal(3, (await world.Reader.RecordAsync(a))["imageIds"]!.AsArray().Count);
        // The retired record's own use of the gull is no longer referenced by any published record.
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE use_id = '{bGallery[0]}' AND holder_kind = 'record'"));

        // Two studios with the same logo: no choice is needed, and the survivor keeps its own use.
        var (sa, sb) = (ids["sa"], ids["sb"]);
        var survivorLogo = await DocumentFieldAsync(share, sa, "logoImageId");
        Assert.NotEqual(survivorLogo, await DocumentFieldAsync(share, sb, "logoImageId"));
        var studios = await PreviewMergeAsync(moderator, sa, sb);
        Assert.Empty(studios["unresolved"]!.AsArray());
        Assert.Equal("same", Field(studios, "logoImageId")["status"]!.GetValue<string>());
        await MergeAsync(moderator, sa, sb);
        Assert.Equal(survivorLogo, await DocumentFieldAsync(share, sa, "logoImageId"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task A_merge_carries_the_retired_records_logo_even_while_artwork_is_turned_off()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var logo = await world.Carla.UploadAsync(TestImages.Png(400, 200), "logo");
        var submitted = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("s", "studio", new { name = "Gull Island Films", logoImageId = logo.Id }));
        var retired = (await world.Admin.ApproveAsync(submitted, 1)).RecordIds!["s"];
        var survivor = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Gull Island" })))["s"];
        await world.Admin.SetArtworkAsync(false);

        // The moderator never uploaded the logo, and artwork is off: the merge only moves what the records already show.
        await MergeAsync(moderator, survivor, retired);
        Assert.Equal(logo.Id, await DocumentFieldAsync(share, survivor, "logoImageId"));
        Assert.Null((await world.Reader.RecordAsync(survivor))["logoImageId"]);
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE holder_kind = 'record' AND record_id = '{retired}'"));

        await world.Admin.SetArtworkAsync(true);
        Assert.Equal(logo.Id, (await world.Reader.RecordAsync(survivor))["logoImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await world.Reader.ImageStatusAsync(logo.Id));
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task A_revision_whose_artwork_a_reviewer_hid_cannot_be_restored_and_earlier_artwork_returns_once_visible()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var (first, second) = (await world.Carla.UploadAsync(TestImages.Jpeg(1280, 720)), await world.Carla.UploadAsync(TestImages.Jpeg(1024, 576)));
        var id = await ImageScenario.PublishVideoWithImagesAsync(world.Carla, world.Admin, "Night ferry", first.Id, second.Id);
        // Revision 2 drops the first image, which then no published record shows.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "video", 1, new { title = "Night ferry", imageIds = new[] { second.Id } }));
        await moderator.SetVisibilityAsync(first.Id, hidden: true);

        var blocked = await moderator.PostAsync<JsonObject>($"{History(id)}/1/restore/preview", new { });
        Assert.Null(blocked["previewToken"]);
        Assert.Contains(blocked["obstacles"]!.AsArray(), o => o!["code"]!.GetValue<string>() == "image_hidden" && o["field"]!.GetValue<string>() == "coverImageId");
        Assert.Contains(blocked["obstacles"]!.AsArray(), o => o!["code"]!.GetValue<string>() == "image_hidden" && o["field"]!.GetValue<string>() == "imageIds");
        using (var refused = await moderator.SendAsync(HttpMethod.Post, $"{History(id)}/1/restore", new { currentRevision = 2, previewToken = "none" }))
        {
            Assert.Equal("restoration_blocked", (await MemberClient.ReadError(refused, HttpStatusCode.Conflict)).Code);
        }
        Assert.Equal([second.Id], await GalleryAsync(share, id));

        // A token from before the image was hidden does not lift the restriction either: the check runs again at commit.
        await moderator.SetVisibilityAsync(first.Id, hidden: false, reason: null);
        var preview = await moderator.PostAsync<JsonObject>($"{History(id)}/1/restore/preview", new { });
        Assert.Empty(preview["obstacles"]!.AsArray());
        Assert.Empty(preview["proposal"]!["errors"]!.AsArray());
        await moderator.SetVisibilityAsync(first.Id, hidden: true);
        using (var stale = await moderator.SendAsync(HttpMethod.Post, $"{History(id)}/1/restore",
            new { currentRevision = 2, previewToken = preview["previewToken"]!.GetValue<string>() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }
        Assert.Equal([second.Id], await GalleryAsync(share, id));

        // Visible again, the earlier artwork returns with the restoration, although the moderator never uploaded it.
        await moderator.SetVisibilityAsync(first.Id, hidden: false, reason: null);
        var again = await moderator.PostAsync<JsonObject>($"{History(id)}/1/restore/preview", new { });
        var restored = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await moderator.SendAsync(HttpMethod.Post, $"{History(id)}/1/restore",
            new { currentRevision = 2, previewToken = again["previewToken"]!.GetValue<string>() }));
        Assert.Equal("published", restored.Outcome);
        Assert.Equal([first.Id, second.Id], await GalleryAsync(share, id));
        Assert.Equal(first.Id, (await world.Reader.RecordAsync(id))["coverImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await world.Reader.ImageStatusAsync(first.Id));
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task A_revision_whose_image_is_no_longer_stored_cannot_be_restored_and_a_lost_file_is_listed_as_missing()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");

        // The use of an image of revision 1 is gone: the preview names the obstacle and the restoration is refused.
        var (first, second) = (await world.Carla.UploadAsync(TestImages.Jpeg(1280, 720)), await world.Carla.UploadAsync(TestImages.Jpeg(1024, 576)));
        var id = await ImageScenario.PublishVideoWithImagesAsync(world.Carla, world.Admin, "Night ferry", first.Id, second.Id);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "video", 1, new { title = "Night ferry", imageIds = new[] { second.Id } }));
        // Retained revisions keep their images referenced, so only a direct deletion of the use reaches this state.
        await M2Scenario.ExecuteAsync(share.Database, $"DELETE FROM image_uses WHERE id = '{first.Id}'");
        var blocked = await moderator.PostAsync<JsonObject>($"{History(id)}/1/restore/preview", new { });
        Assert.Null(blocked["previewToken"]);
        Assert.Contains(blocked["obstacles"]!.AsArray(), o => o!["code"]!.GetValue<string>() == "image_unavailable" && o["field"]!.GetValue<string>() == "coverImageId");
        Assert.Contains(blocked["obstacles"]!.AsArray(), o => o!["code"]!.GetValue<string>() == "image_unavailable" && o["field"]!.GetValue<string>() == "imageIds");
        using (var refused = await moderator.SendAsync(HttpMethod.Post, $"{History(id)}/1/restore", new { currentRevision = 2, previewToken = "none" }))
        {
            Assert.Equal("restoration_blocked", (await MemberClient.ReadError(refused, HttpStatusCode.Conflict)).Code);
        }
        Assert.Equal([second.Id], await GalleryAsync(share, id));

        // The check runs again at commit: a token taken while the image was stored does not restore it.
        var (third, fourth) = (await world.Carla.UploadAsync(TestImages.Jpeg(1200, 700)), await world.Carla.UploadAsync(TestImages.Jpeg(1000, 560)));
        var other = await ImageScenario.PublishVideoWithImagesAsync(world.Carla, world.Admin, "Harbor fog", third.Id, fourth.Id);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(other, "video", 1, new { title = "Harbor fog", imageIds = new[] { fourth.Id } }));
        var preview = await moderator.PostAsync<JsonObject>($"{History(other)}/1/restore/preview", new { });
        Assert.Empty(preview["obstacles"]!.AsArray());
        await M2Scenario.ExecuteAsync(share.Database, $"DELETE FROM image_uses WHERE id = '{third.Id}'");
        using (var stale = await moderator.SendAsync(HttpMethod.Post, $"{History(other)}/1/restore",
            new { currentRevision = 2, previewToken = preview["previewToken"]!.GetValue<string>() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Contains("image_unavailable", await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal([fourth.Id], await GalleryAsync(share, other));

        // A file lost from the bucket while its use remains is not an obstacle (decision record 0017): the restored
        // record stays readable, the image answers 404, and Administrators find it in the list of missing images.
        var (fifth, sixth) = (await world.Carla.UploadAsync(TestImages.Jpeg(1100, 640)), await world.Carla.UploadAsync(TestImages.Jpeg(900, 500)));
        var lost = await ImageScenario.PublishVideoWithImagesAsync(world.Carla, world.Admin, "Tidal flats", fifth.Id, sixth.Id);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(lost, "video", 1, new { title = "Tidal flats", imageIds = new[] { sixth.Id } }));
        var lostSha = (await FileOfAsync(share, fifth.Id))!;
        await images.Storage.DeleteAsync(Metashare.Server.Features.Images.ImageKeys.Image(lostSha), CancellationToken.None);
        await images.Storage.DeleteAsync(Metashare.Server.Features.Images.ImageKeys.Thumbnail(lostSha), CancellationToken.None);
        var again = await moderator.PostAsync<JsonObject>($"{History(lost)}/1/restore/preview", new { });
        var restored = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await moderator.SendAsync(HttpMethod.Post, $"{History(lost)}/1/restore",
            new { currentRevision = 2, previewToken = again["previewToken"]!.GetValue<string>() }));
        Assert.Equal("published", restored.Outcome);
        Assert.Equal("Tidal flats", (await world.Reader.RecordAsync(lost))["title"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, await world.Reader.ImageStatusAsync(fifth.Id));
        var missing = await world.Admin.GetAsync<JsonObject>("/api/web/admin/images/missing");
        var item = Assert.Single(missing["items"]!.AsArray(), i => i!["imageId"]!.GetValue<string>() == fifth.Id);
        Assert.Contains(lost, item!["recordIds"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-11")]
    public async Task Archive_retention_releases_the_images_of_a_deleted_record_and_keeps_images_other_records_use()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var (own, shared) = (await world.Carla.UploadAsync(TestImages.Jpeg(1280, 720)), await world.Carla.UploadAsync(TestImages.Jpeg(800, 600)));
        var doomed = await ImageScenario.PublishVideoWithImagesAsync(world.Carla, world.Admin, "Low tide", own.Id, shared.Id);
        var staying = (await world.Admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("High tide", "w", [shared.Id])))["w"];
        // The second record shows the same file through its own use (decision record 0017, proposed decision 6).
        var stayingUse = (await DocumentFieldAsync(share, staying, "coverImageId"))!;
        Assert.Equal(await FileOfAsync(share, shared.Id), await FileOfAsync(share, stayingUse));
        var (ownFile, sharedFile) = ((await FileOfAsync(share, own.Id))!, (await FileOfAsync(share, shared.Id))!);

        await world.Admin.SetRetentionDaysAsync(30);
        await world.Admin.ArchiveAsync(doomed);
        Assert.Equal(HttpStatusCode.NotFound, await world.Reader.ImageStatusAsync(own.Id));
        // Retention deletes the record after 30 days; the approval's detailed data expires at the same time.
        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Carla, world.Reader);
        await share.RunDueActionsAsync();
        await share.AdvanceAsync(TimeSpan.FromHours(2), world.Admin, world.Carla, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, doomed));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE use_id = '{own.Id}'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_files WHERE sha256 = '{ownFile}' AND unreferenced_since IS NOT NULL"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_files WHERE sha256 = '{sharedFile}' AND unreferenced_since IS NULL"));
        // The file waits the full deletion delay, which also covers restores of recent backups.
        Assert.Contains(await images.StoredKeysAsync(), k => k.Contains(ownFile, StringComparison.Ordinal));

        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Carla, world.Reader);
        await share.RunDueActionsAsync();
        var keys = await images.StoredKeysAsync();
        Assert.DoesNotContain(keys, k => k.Contains(ownFile, StringComparison.Ordinal));
        Assert.Contains(keys, k => k.Contains(sharedFile, StringComparison.Ordinal));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_files WHERE sha256 = '{ownFile}'"));
        Assert.Equal(stayingUse, (await world.Reader.RecordAsync(staying))["coverImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await world.Reader.ImageStatusAsync(stayingUse));
    }
}
