using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data.Migrations;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// One opaque ID and one review status per approved use of an image (vision: published artwork only, 815; dedupe once
/// per share, 930; decision record 0017, proposed decision 6). A reused image is stored once, but each record it is
/// published on gets its own use, so hiding it on one record leaves the other as it is, and the file leaves storage
/// only after no use of it is referenced any more. Existing records that shared a use are separated by migration.
/// </summary>
public sealed class ClosureImageUseTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private const string Migration = "202612153100_image_use_per_record.sql";

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task A_reused_image_gets_its_own_use_on_each_record_and_hiding_one_leaves_the_other()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await rhea.CreateApiKeyAsync("Library")).Secret);

        var original = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var harbor = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbor at dawn", original.Id);

        // Cleo reuses Carla's published image; the proposal names Carla's use, the published record its own.
        var pier = await ImageScenario.PublishVideoWithImagesAsync(cleo, admin, "Pier at dusk", original.Id);
        var pierDocument = await rhea.RecordAsync(pier);
        var reused = pierDocument["coverImageId"]!.GetValue<string>();
        Assert.NotEqual(original.Id, reused);
        Assert.Equal([reused], pierDocument["imageIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(original.Id, (await rhea.RecordAsync(harbor))["coverImageId"]!.GetValue<string>());
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_files"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
        Assert.Equal(2, (await images.StoredKeysAsync()).Count);
        Assert.Equal("carla", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT m.username FROM image_uses u JOIN members m ON m.id = u.uploaded_by WHERE u.id = '{reused}'"));
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{original.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{reused}")).StatusCode);

        // A report that hides the image on the pier leaves the harbor's image visible, in the web app and the source API.
        await admin.SetVisibilityAsync(reused, hidden: true);
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(reused));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{reused}")).StatusCode);
        Assert.Null((await rhea.RecordAsync(pier))["coverImageId"]);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(original.Id));
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{original.Id}")).StatusCode);
        Assert.Equal(original.Id, (await rhea.RecordAsync(harbor))["coverImageId"]!.GetValue<string>());

        // An edit of the pier keeps the use it shows: the hidden image stays hidden and keeps its ID.
        var pierRecord = await admin.JsonAsync($"/api/web/records/{pier}");
        await admin.PublishDirectlyAsync(M2Scenario.Edit(pier, "video", pierRecord["revision"]!.GetValue<int>(),
            new { title = "Pier at night", imageIds = new[] { reused }, coverImageId = reused }));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(reused));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task One_upload_on_two_new_records_of_one_proposal_publishes_as_two_uses()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var portrait = await admin.UploadAsync(TestImages.Png(300, 400), "portrait");

        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("p1", "person", new { name = "Ada Example", portraitImageId = portrait.Id }),
            M2Scenario.Create("p2", "person", new { name = "Bea Example", portraitImageId = portrait.Id }));
        var first = (await admin.RecordAsync(ids["p1"]))["portraitImageId"]!.GetValue<string>();
        var second = (await admin.RecordAsync(ids["p2"]))["portraitImageId"]!.GetValue<string>();
        Assert.Equal(portrait.Id, first);
        Assert.NotEqual(first, second);
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM (SELECT use_id FROM image_references WHERE holder_kind = 'record' GROUP BY use_id HAVING count(*) > 1) shared"));
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task A_file_stays_while_any_use_needs_it_and_leaves_storage_once_no_use_is_referenced()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var logo = await admin.UploadAsync(TestImages.Png(256, 256), "logo");
        var first = await admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Lumen Works", logoImageId = logo.Id }));
        var second = await admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Harbor Collective", logoImageId = logo.Id }));
        var copy = (await admin.RecordAsync(second["s"]))["logoImageId"]!.GetValue<string>();
        Assert.NotEqual(logo.Id, copy);
        var sha = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT file_sha256 FROM image_uses WHERE id = '{copy}'");

        // The second studio's use loses every reference: the file stays, because the first studio still needs it.
        await M2Scenario.ExecuteAsync(share.Database, $"DELETE FROM image_references WHERE use_id = '{copy}'");
        share.Clock.Advance(TimeSpan.FromDays(31));
        await share.RunDueActionsAsync();
        share.Clock.Advance(TimeSpan.FromDays(31));
        await share.RunDueActionsAsync();
        Assert.Equal(2, (await images.StoredKeysAsync()).Count(k => k.Contains(sha!, StringComparison.Ordinal)));
        Assert.Null(await DatabaseSnapshot.ScalarAsync<DateTime?>(share.Database, $"SELECT unreferenced_since FROM image_files WHERE sha256 = '{sha}'"));

        // Once no use of the file is referenced, the file leaves storage after the delay.
        await M2Scenario.ExecuteAsync(share.Database, $"DELETE FROM image_references WHERE use_id = '{logo.Id}'");
        share.Clock.Advance(TimeSpan.FromHours(1));
        await share.RunDueActionsAsync();
        share.Clock.Advance(TimeSpan.FromDays(31));
        await share.RunDueActionsAsync();
        Assert.DoesNotContain(await images.StoredKeysAsync(), k => k.Contains(sha!, StringComparison.Ordinal));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM image_uses WHERE file_sha256 = '{sha}'"));
        _ = first;
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task The_migration_separates_uses_that_existing_records_share_and_artwork_delivery_keeps_working()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await rhea.CreateApiKeyAsync("Library")).Secret);
        var cover = await admin.UploadAsync(TestImages.Jpeg(1280, 720));
        var older = await ImageScenario.PublishVideoWithImagesAsync(admin, admin, "Harbor at dawn", cover.Id);
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var newer = await ImageScenario.PublishVideoWithImagesAsync(admin, admin, "Pier at dusk", cover.Id);

        // The state an earlier version left: both records and their revisions name one use.
        await M2Scenario.ExecuteAsync(share.Database, $"""
            ALTER TABLE image_references DROP CONSTRAINT image_references_one_record_per_use;
            UPDATE records SET document = document || jsonb_build_object('imageIds', jsonb_build_array('{cover.Id}'), 'coverImageId', '{cover.Id}') WHERE id = '{newer}';
            UPDATE record_revisions SET document = document || jsonb_build_object('imageIds', jsonb_build_array('{cover.Id}'), 'coverImageId', '{cover.Id}') WHERE record_id = '{newer}';
            DELETE FROM image_uses u WHERE NOT EXISTS (SELECT 1 FROM image_references r WHERE r.use_id = u.id);
            """);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
        await admin.SetVisibilityAsync(cover.Id, hidden: true, reason: "Reported as unsuitable.");

        var script = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly).Single(s => s.Name == Migration);
        await M2Scenario.ExecuteAsync(share.Database, $"BEGIN;\n{script.Sql}\nCOMMIT;");

        // The record that used the image first keeps the ID; the other gets its own use of the same file, hidden as before.
        Assert.Equal(cover.Id, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document ->> 'coverImageId' FROM records WHERE id = '{older}'"));
        var separated = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document ->> 'coverImageId' FROM records WHERE id = '{newer}'");
        Assert.NotEqual(cover.Id, separated);
        Assert.Matches("^[A-Za-z0-9]{22}$", separated!);
        Assert.Equal(separated, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document -> 'imageIds' ->> 0 FROM records WHERE id = '{newer}'"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM record_revisions WHERE record_id = '{newer}' AND document::text LIKE '%{cover.Id}%'"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(DISTINCT file_sha256) FROM image_uses"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses WHERE hidden_at IS NOT NULL"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM image_references WHERE use_id = '{separated}' AND holder_kind IN ('record', 'revision')"));

        // Revealing the image on one record now leaves the other hidden; delivery and the source documents follow each use.
        await admin.SetVisibilityAsync(separated!, hidden: false, reason: null);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(separated!));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(cover.Id));
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync($"v1/artwork/{separated}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"v1/artwork/{cover.Id}")).StatusCode);
        var page = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 10 });
        var byTitle = page.Items.ToDictionary(i => i["video"]!["title"]!.GetValue<string>(), i => i);
        Assert.Equal(separated, byTitle["Pier at dusk"]["video"]!["primaryPreviewImageId"]!.GetValue<string>());
        Assert.Null(byTitle["Harbor at dawn"]["video"]!["primaryPreviewImageId"]);

        // The constraint is back: two current records can no longer share a use.
        var conflict = await Assert.ThrowsAnyAsync<Exception>(() => M2Scenario.ExecuteAsync(share.Database,
            $"UPDATE records SET document = document || jsonb_build_object('imageIds', jsonb_build_array('{cover.Id}'), 'coverImageId', '{cover.Id}') WHERE id = '{newer}'"));
        Assert.Contains("image_references_one_record_per_use", conflict.Message, StringComparison.Ordinal);
    }
}
