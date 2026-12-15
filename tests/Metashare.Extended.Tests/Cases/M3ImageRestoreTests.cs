using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Images;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Images and backups with the storage container and the fake clock. M3-17: image associations, profile pictures, and
/// the share logo survive a backup and restore, and the file holds neither the storage credentials nor anything derived
/// from them. M3-21: after restoring an older backup, images removed since then are available again because of the
/// deletion delay, an image whose file is gone leaves its record readable and appears in the Administrators' list of
/// missing images, and files the restored database does not know leave storage only after the delay.
/// </summary>
public sealed class M3ImageRestoreTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-17")]
    public async Task Image_associations_and_the_logo_survive_a_restore_and_the_file_holds_no_storage_credentials()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var bucket = images.Bucket!;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var logoBytes = TestImages.Png(400, 200);
        using (var logo = await admin.SendImageAsync(HttpMethod.Put, "/api/web/admin/share-logo", logoBytes, "image/png"))
        {
            await MemberClient.Expect(logo, HttpStatusCode.OK);
        }
        var cover = await carla.UploadAsync(TestImages.Jpeg(1600, 900));
        var still = await carla.UploadAsync(TestImages.Png(800, 600));
        var video = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbour at dusk", cover.Id, still.Id);
        var studioLogo = await admin.UploadAsync(TestImages.Png(512, 512), "logo");
        var portrait = await admin.UploadAsync(TestImages.Jpeg(600, 800), "portrait");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Quayside Pictures", logoImageId = studioLogo.Id }),
            M2Scenario.Create("p", "person", new { name = "Ines Quay", portraitImageId = portrait.Id }));
        using (var picture = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(500, 500)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }
        var pictureId = (await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;
        var coverBytes = (await rhea.FetchImageAsync(cover.Id)).Body;
        var fingerprint = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT fingerprint FROM object_storage_state");
        Assert.NotNull(fingerprint);

        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);
        var before = await BackupScenario.DigestAsync(share.Database);
        Assert.Contains(before, t => t.Key == "image_references" && !t.Value.StartsWith("0:", StringComparison.Ordinal));

        // The file holds the image rows but neither the keys, the connection, nor the digest derived from them.
        var manifest = BackupScenario.ReadManifest(path);
        Assert.Contains(manifest.Tables, t => t.Table == "share_logo" && t.Rows == 1);
        Assert.Contains(manifest.Tables, t => t.Table == "image_uses" && t.Rows == 5);
        Assert.Contains(manifest.ExcludedTables, e => e.Table == "object_storage_state" && e.Rows == 1);
        Assert.Contains(manifest.ExcludedTables, e => e.Table == "image_storage_orphans");
        var contents = UnpackedText(path);
        foreach (var secret in new[] { bucket.AccessKey, bucket.SecretKey, fingerprint!, bucket.Name, bucket.Endpoint.Authority })
        {
            Assert.DoesNotContain(secret, contents, StringComparison.Ordinal);
        }

        // A restore into a fresh database with the same bucket brings back every association.
        var target = await postgres.CreateDatabaseAsync();
        var restored = await BackupScenario.RestoreAsync(target, path, share.Clock);
        Assert.Equal(5L, restored["imageFiles"]!.GetValue<long>());
        Assert.Equal(before, await BackupScenario.DigestAsync(target));
        await using var fresh = await ImageShare.StartOnBucketAsync(postgres, bucket, database: target, startAt: share.Clock.GetUtcNow().AddMinutes(5));
        var freshAdmin = fresh.Share.NewMember();
        await freshAdmin.SignInAsync(ShareScenario.AdministratorName);
        await freshAdmin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        var freshRhea = fresh.Share.NewMember();
        await freshRhea.SignInAsync("rhea");

        var document = await freshRhea.RecordAsync(video);
        Assert.Equal([cover.Id, still.Id], document["imageIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal(cover.Id, document["coverImageId"]!.GetValue<string>());
        Assert.Equal(studioLogo.Id, (await freshRhea.RecordAsync(ids["s"]))["logoImageId"]!.GetValue<string>());
        Assert.Equal(portrait.Id, (await freshRhea.RecordAsync(ids["p"]))["portraitImageId"]!.GetValue<string>());
        var delivered = await freshRhea.FetchImageAsync(cover.Id);
        Assert.Equal(HttpStatusCode.OK, delivered.Status);
        Assert.Equal(coverBytes, delivered.Body);
        foreach (var id in new[] { still.Id, studioLogo.Id, portrait.Id, pictureId })
        {
            Assert.Equal(HttpStatusCode.OK, await freshRhea.ImageStatusAsync(id));
        }
        using (var logo = await fresh.Share.NewMember().Http.GetAsync("/api/web/share/logo"))
        {
            Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
            using var original = await share.NewMember().Http.GetAsync("/api/web/share/logo");
            Assert.Equal(await original.Content.ReadAsByteArrayAsync(), await logo.Content.ReadAsByteArrayAsync());
        }

        // The restored share verifies its own connection again before artwork can be switched on anew.
        var status = await freshAdmin.StorageStatusAsync();
        Assert.Equal((true, false), (status.Configured, status.Verified));
        Assert.True((await freshAdmin.VerifyStorageAsync()).Verified);
    }

    [Fact]
    [Trait("Case", "M3-21")]
    public async Task After_restoring_an_older_backup_removed_images_return_missing_ones_are_listed_and_unknown_files_wait_for_the_delay()
    {
        // The backed-up share keeps running without a worker; the restored share is a second server on the same bucket.
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var bucket = images.Bucket!;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        await share.AddMemberAsync(admin, "reader", "rhea");

        var kept = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var keptVideo = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Salt marsh", kept.Id);
        var lost = await carla.UploadAsync(TestImages.Png(1024, 768));
        var lostVideo = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Fog bank", lost.Id);
        var drafted = await carla.UploadAsync(TestImages.Jpeg(900, 900));
        var draft = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Draft with a still", "new-1", [drafted.Id]));
        using (var picture = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(500, 500)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }
        var pictureId = (await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;

        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);

        // After the backup: the draft is discarded (its image waits for the delay), the profile picture is removed (it
        // leaves storage at once), a new video adds an image, and the provider loses the files of one image.
        share.Clock.Advance(TimeSpan.FromHours(1));
        await carla.SignInAsync("carla");
        (await carla.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{draft.Id}")).Dispose();
        (await carla.SendAsync(HttpMethod.Delete, "/api/web/account/picture")).Dispose();
        var added = await carla.UploadAsync(TestImages.Png(1200, 675));
        await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Night ferry", added.Id);
        var addedSha = await FileOfAsync(share, added.Id);
        var lostSha = await FileOfAsync(share, lost.Id);
        await images.Storage.DeleteAsync(ImageKeys.Image(lostSha), CancellationToken.None);
        await images.Storage.DeleteAsync(ImageKeys.Thumbnail(lostSha), CancellationToken.None);
        share.Clock.Advance(TimeSpan.FromDays(10));
        await share.RunDueActionsAsync();
        var draftedSha = await FileOfAsync(share, drafted.Id);
        Assert.Equal(2, await StoredCountAsync(images, draftedSha));
        var restoreAt = share.Clock.GetUtcNow();

        // Restore the ten-day-old backup and start the share on the same bucket.
        var target = await postgres.CreateDatabaseAsync();
        var restored = await BackupScenario.RestoreAsync(target, path, share.Clock);
        Assert.Contains("images", restored["postRestoreSteps"]!.AsArray().Select(s => s!.GetValue<string>()));
        await using var fresh = await ImageShare.StartOnBucketAsync(postgres, bucket, database: target, startAt: restoreAt);
        await fresh.Share.RunDueActionsAsync();
        var freshAdmin = fresh.Share.NewMember();
        await freshAdmin.SignInAsync(ShareScenario.AdministratorName);
        await freshAdmin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        var freshCarla = fresh.Share.NewMember();
        await freshCarla.SignInAsync("carla");
        var freshRhea = fresh.Share.NewMember();
        await freshRhea.SignInAsync("rhea");

        // Images removed within the last 30 days are available again.
        Assert.Equal(HttpStatusCode.OK, await freshRhea.ImageStatusAsync(kept.Id));
        Assert.Equal(HttpStatusCode.OK, await freshCarla.ImageStatusAsync(drafted.Id));
        Assert.Equal(HttpStatusCode.OK, await freshCarla.ImageStatusAsync(drafted.Id, thumbnail: true));

        // Images whose files are gone leave their records readable and are listed for Administrators only.
        var lostDocument = await freshRhea.RecordAsync(lostVideo);
        Assert.Equal("Fog bank", lostDocument["title"]!.GetValue<string>());
        Assert.Equal([lost.Id], lostDocument["imageIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, await freshRhea.ImageStatusAsync(lost.Id));
        Assert.Equal(HttpStatusCode.NotFound, await freshRhea.ImageStatusAsync(pictureId));
        Assert.Equal("Salt marsh", (await freshRhea.RecordAsync(keptVideo))["title"]!.GetValue<string>());
        var missing = await freshAdmin.GetAsync<JsonObject>("/api/web/admin/images/missing");
        Assert.Equal(2, missing["files"]!.GetValue<int>());
        var items = missing["items"]!.AsArray().ToDictionary(i => i!["imageId"]!.GetValue<string>(), i => i!);
        Assert.Equal(new[] { lost.Id, pictureId }.Order(StringComparer.Ordinal), items.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([lostVideo], items[lost.Id]["recordIds"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal(("video", false), (items[lost.Id]["purpose"]!.GetValue<string>(), items[lost.Id]["profilePicture"]!.GetValue<bool>()));
        Assert.Equal(("profile", true), (items[pictureId]["purpose"]!.GetValue<string>(), items[pictureId]["profilePicture"]!.GetValue<bool>()));
        await freshRhea.FailAsync(HttpMethod.Get, "/api/web/admin/images/missing", null, HttpStatusCode.Forbidden);

        // The image added after the backup is unknown to the restored database: recorded now, removed only after 30 days.
        Assert.Equal(2, await StoredCountAsync(fresh, addedSha));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(fresh.Share.Database, $"SELECT count(*) FROM image_storage_orphans WHERE object_key LIKE '%{addedSha}%'"));
        await AdvanceAndRunAsync(fresh, TimeSpan.FromDays(29));
        Assert.Equal(2, await StoredCountAsync(fresh, addedSha));
        Assert.Equal(2, await StoredCountAsync(fresh, await FileOfAsync(fresh.Share, kept.Id)));
        await AdvanceAndRunAsync(fresh, TimeSpan.FromDays(2));
        Assert.Equal(0, await StoredCountAsync(fresh, addedSha));
        Assert.Equal(2, await StoredCountAsync(fresh, await FileOfAsync(fresh.Share, kept.Id)));
    }

    [Fact]
    [Trait("Case", "M3-21")]
    public async Task A_backup_older_than_30_days_restores_with_files_the_cleanup_removed_listed_as_missing_and_their_records_readable()
    {
        // Vision, Images after a restore: with a backup older than 30 days individual files can be missing. The
        // affected records stay readable, Administrators see the missing images, and unknown files wait for the delay.
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var kept = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var keptVideo = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Salt marsh", kept.Id);
        var early = await carla.UploadAsync(TestImages.Png(1024, 768));
        var earlyVideo = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Fog bank", early.Id);
        var late = await carla.UploadAsync(TestImages.Jpeg(900, 900));
        var lateVideo = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Low tide", late.Id);
        var (keptSha, earlySha, lateSha) = (await FileOfAsync(share, kept.Id), await FileOfAsync(share, early.Id), await FileOfAsync(share, late.Id));

        using var directory = new BackupDirectory();
        var (path, _) = await share.CreateBackupAsync(directory);
        var backupAt = share.Clock.GetUtcNow();

        // After the backup, archive retention deletes "Fog bank" within two days and "Low tide" on day 52. A video
        // published after the backup adds a file. The approved submissions keep their images referenced for 30 days, so
        // the file of "Fog bank" is unreferenced from about day 30 and that of "Low tide" from day 52.
        share.Clock.Advance(TimeSpan.FromHours(1));
        await admin.SetRetentionDaysAsync(1);
        await admin.ArchiveAsync(earlyVideo, "The entry was a placeholder.");
        var added = await carla.UploadAsync(TestImages.Png(1200, 675));
        await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Night ferry", added.Id);
        var addedSha = await FileOfAsync(share, added.Id);
        await AdvanceAndRunAsync(images, TimeSpan.FromDays(2));
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, earlyVideo));
        await AdvanceUntilAsync(images, backupAt.AddDays(50));
        await admin.SignInAsync(ShareScenario.AdministratorName);
        await admin.ArchiveAsync(lateVideo, "Superseded by a better record.");
        await AdvanceAndRunAsync(images, TimeSpan.FromDays(2));
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, lateVideo));

        // On day 75 the cleanup has deleted the file of "Fog bank" but not yet that of "Low tide".
        await AdvanceUntilAsync(images, backupAt.AddDays(75));
        Assert.Equal((2, 0, 2), (await StoredCountAsync(images, keptSha), await StoredCountAsync(images, earlySha), await StoredCountAsync(images, lateSha)));
        var restoreAt = share.Clock.GetUtcNow();

        // Restore the 75-day-old backup and start the share on the same bucket.
        var target = await postgres.CreateDatabaseAsync();
        await BackupScenario.RestoreAsync(target, path, share.Clock);
        await using var fresh = await ImageShare.StartOnBucketAsync(postgres, images.Bucket!, database: target, startAt: restoreAt);
        await fresh.Share.RunDueActionsAsync();
        var freshAdmin = fresh.Share.NewMember();
        await freshAdmin.SignInAsync(ShareScenario.AdministratorName);
        await freshAdmin.PostAsync<JsonObject>("/api/web/admin/restore-review/reopen", new { });
        var freshRhea = fresh.Share.NewMember();
        await freshRhea.SignInAsync("rhea");

        // Both deleted videos are published again. The image removed within the last 30 days is delivered; the one
        // whose file the cleanup deleted earlier is missing, while its record stays readable with its image ID.
        Assert.Equal(HttpStatusCode.OK, await freshRhea.ImageStatusAsync(kept.Id));
        Assert.Equal(HttpStatusCode.OK, await freshRhea.ImageStatusAsync(late.Id));
        Assert.Equal(HttpStatusCode.OK, await freshRhea.ImageStatusAsync(late.Id, thumbnail: true));
        Assert.Equal("Low tide", (await freshRhea.RecordAsync(lateVideo))["title"]!.GetValue<string>());
        var earlyDocument = await freshRhea.RecordAsync(earlyVideo);
        Assert.Equal("Fog bank", earlyDocument["title"]!.GetValue<string>());
        Assert.Equal([early.Id], earlyDocument["imageIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, await freshRhea.ImageStatusAsync(early.Id));
        Assert.Equal(HttpStatusCode.NotFound, await freshRhea.ImageStatusAsync(early.Id, thumbnail: true));
        Assert.Equal("Salt marsh", (await freshRhea.RecordAsync(keptVideo))["title"]!.GetValue<string>());

        // Only the lost file is listed, with the record that shows it, and only for Administrators.
        var missing = await freshAdmin.GetAsync<JsonObject>("/api/web/admin/images/missing");
        Assert.Equal(1, missing["files"]!.GetValue<int>());
        var item = Assert.Single(missing["items"]!.AsArray())!;
        Assert.Equal(early.Id, item["imageId"]!.GetValue<string>());
        Assert.Equal([earlyVideo], item["recordIds"]!.AsArray().Select(r => r!.GetValue<string>()));
        await freshRhea.FailAsync(HttpMethod.Get, "/api/web/admin/images/missing", null, HttpStatusCode.Forbidden);

        // The file added after the backup is unknown to the restored database and leaves storage only after the delay;
        // the files the restored records use stay.
        Assert.Equal(2, await StoredCountAsync(fresh, addedSha));
        await AdvanceAndRunAsync(fresh, TimeSpan.FromDays(29));
        Assert.Equal(2, await StoredCountAsync(fresh, addedSha));
        await AdvanceAndRunAsync(fresh, TimeSpan.FromDays(2));
        Assert.Equal((0, 2, 2), (await StoredCountAsync(fresh, addedSha), await StoredCountAsync(fresh, keptSha), await StoredCountAsync(fresh, lateSha)));
    }

    /// <summary>The text of the backup file and of every unpacked entry, to search for values that must not be in it.</summary>
    private static string UnpackedText(string path)
    {
        var text = new StringBuilder(Encoding.Latin1.GetString(File.ReadAllBytes(path)));
        using var archive = ZipFile.OpenRead(path);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text.Append('\n').Append(entry.FullName).Append('\n').Append(reader.ReadToEnd());
        }
        return text.ToString();
    }

    private static async Task AdvanceAndRunAsync(ImageShare images, TimeSpan by)
    {
        images.Share.Clock.Advance(by);
        await images.Share.RunDueActionsAsync();
    }

    /// <summary>Advances the fake clock to the moment in steps of at most four days, running due actions after each.</summary>
    private static async Task AdvanceUntilAsync(ImageShare images, DateTimeOffset until)
    {
        while (images.Share.Clock.GetUtcNow() < until)
        {
            var step = until - images.Share.Clock.GetUtcNow();
            await AdvanceAndRunAsync(images, step < TimeSpan.FromDays(4) ? step : TimeSpan.FromDays(4));
        }
    }

    private static async Task<string> FileOfAsync(TestShare share, string useId) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT file_sha256 FROM image_uses WHERE id = '{useId}'"))!;

    private static async Task<int> StoredCountAsync(ImageShare images, string sha) =>
        (await images.StoredKeysAsync()).Count(k => k.Contains(sha, StringComparison.Ordinal));
}
