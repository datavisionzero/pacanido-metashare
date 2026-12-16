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
    private const string DecisionMigration = "202612153700_image_use_decisions.sql";

    private static async Task MigrateAsync(TestShare share, string name)
    {
        var script = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly).Single(s => s.Name == name);
        await M2Scenario.ExecuteAsync(share.Database, $"BEGIN;\n{script.Sql}\nCOMMIT;");
    }

    /// <summary>Makes <paramref name="record"/> and its revisions show <paramref name="useId"/>, as records did before uses were separated.</summary>
    private static string ShareUse(string record, string useId) => $"""
        UPDATE records SET document = document || jsonb_build_object('imageIds', jsonb_build_array('{useId}'), 'coverImageId', '{useId}') WHERE id = '{record}';
        UPDATE record_revisions SET document = document || jsonb_build_object('imageIds', jsonb_build_array('{useId}'), 'coverImageId', '{useId}') WHERE record_id = '{record}';
        """;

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
    public async Task An_image_two_decisions_hid_is_revealed_when_the_last_of_them_is_reversed_in_either_order()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        // Reviewers still see a hidden image, so a Moderator can report it again.
        var mona = await share.AddModeratorAsync(admin, "mona");
        var cover = await admin.UploadAsync(TestImages.Jpeg(1280, 720));
        await ImageScenario.PublishVideoWithImagesAsync(admin, admin, "Harbor at dawn", cover.Id);

        // The first decision hides the image; a later report of the hidden image gets a second decision.
        var subject = (await rhea.ReportImageAsync(cover.Id)).Str("subjectKey");
        var first = await admin.DecideAsync(subject, "hide", "The picture breaks the share rules.");
        await mona.ReportImageAsync(cover.Id, "Still unsuitable.");
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await admin.DecideAsync(subject, "hide", "Confirmed after a second report.");
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(cover.Id));
        share.Clock.Advance(TimeSpan.FromMinutes(1));

        // Reversing the one that hid it first leaves the image hidden by the other; reversing that one reveals it.
        await admin.ReverseAsync(first);
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(cover.Id));
        await admin.ReverseAsync(second);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(cover.Id));

        // An image a reviewer hid directly, before any decision, stays hidden when a later decision is reversed.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.SetVisibilityAsync(cover.Id, hidden: true, reason: "Hidden by a reviewer without a report.");
        await mona.ReportImageAsync(cover.Id, "Unsuitable again.");
        var third = await admin.DecideAsync(subject, "hide", "Agreed.");
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.ReverseAsync(third);
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(cover.Id));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task After_separation_each_use_has_the_visibility_its_own_decisions_give_it_and_pending_work_names_its_use()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var dana = await share.AddMemberAsync(admin, "contributor", "dana");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var logo = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var still = await admin.UploadAsync(TestImages.Jpeg(1024, 576));
        // Carla's video shows the image first; Cleo's video reuses it later.
        var carlas = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbor at dawn", logo.Id);
        var other = await ImageScenario.PublishVideoWithImagesAsync(admin, admin, "Quay at noon", still.Id);
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var cleos = await ImageScenario.PublishVideoWithImagesAsync(cleo, admin, "Pier at dusk", logo.Id);
        var third = await ImageScenario.PublishVideoWithImagesAsync(admin, admin, "Dock at night", still.Id);

        // The state an earlier version left: both pairs of records share one use.
        await M2Scenario.ExecuteAsync(share.Database, $"""
            ALTER TABLE image_references DROP CONSTRAINT image_references_one_record_per_use;
            {ShareUse(cleos, logo.Id)}
            {ShareUse(third, still.Id)}
            DELETE FROM image_uses u WHERE NOT EXISTS (SELECT 1 FROM image_references r WHERE r.use_id = u.id);
            """);
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));

        // Pending work on Cleo's video names the shared use: Dana's draft and Cleo's open submission.
        var cleosRecord = await admin.JsonAsync($"/api/web/records/{cleos}");
        var revision = cleosRecord["revision"]!.GetValue<int>();
        var danasDraft = await dana.CreateDraftAsync(M2Scenario.Edit(cleos, "video", revision,
            new { title = "Pier at dusk (restored)", imageIds = new[] { logo.Id }, coverImageId = logo.Id }));
        var cleosSubmission = await cleo.SubmitForReviewAsync(M2Scenario.Edit(cleos, "video", revision,
            new { title = "Pier at blue hour", imageIds = new[] { logo.Id }, coverImageId = logo.Id }));

        // Rhea reports the image on Cleo's video, and a Moderator hides it. The other shared image was hidden directly.
        var subject = (await rhea.ReportImageAsync(logo.Id)).Str("subjectKey");
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE content_reports SET record_id = '{cleos}' WHERE image_use_id = '{logo.Id}'");
        var decision = await admin.DecideAsync(subject, "hide", "The logo breaks the share rules.");
        Assert.Equal(cleos, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT record_id FROM content_restrictions WHERE image_use_id = '{logo.Id}'"));
        await admin.SetVisibilityAsync(still.Id, hidden: true, reason: "Hidden by a reviewer without a report.");

        await MigrateAsync(share, Migration);
        // What the first separation left: Carla kept the reported use, and Cleo's copy is hidden with no decision.
        var cleosUse = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document ->> 'coverImageId' FROM records WHERE id = '{cleos}'");
        Assert.NotEqual(logo.Id, cleosUse);
        Assert.Equal(logo.Id, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document ->> 'coverImageId' FROM records WHERE id = '{carlas}'"));
        await MigrateAsync(share, DecisionMigration);

        // The decision, its restriction, and the report name Cleo's use; Carla's image is visible again.
        foreach (var table in new[] { "content_reports", "content_decisions", "content_restrictions" })
        {
            Assert.Equal(cleosUse, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT image_use_id FROM {table} WHERE record_id = '{cleos}'"));
        }
        Assert.Equal($"image:{cleosUse}", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT subject_key FROM content_decisions WHERE id = '{decision.Str("id")}'"));
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(logo.Id));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(cleosUse!));
        Assert.Equal(logo.Id, (await rhea.RecordAsync(carlas))["coverImageId"]!.GetValue<string>());
        Assert.Null((await rhea.RecordAsync(cleos))["coverImageId"]);
        // A reviewer's direct decision without a report stays on both uses, with its reason, until a reviewer changes it.
        var thirdUse = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document ->> 'coverImageId' FROM records WHERE id = '{third}'");
        Assert.NotEqual(still.Id, thirdUse);
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM image_uses WHERE id IN ('{still.Id}', '{thirdUse}') AND hidden_reason = 'Hidden by a reviewer without a report.'"));
        Assert.Equal(still.Id, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document ->> 'coverImageId' FROM records WHERE id = '{other}'"));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(still.Id));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(thirdUse!));

        // Pending work on Cleo's video names Cleo's use now, and no record document changed.
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM drafts WHERE id = '{danasDraft.Id}' AND proposal::text LIKE '%{logo.Id}%'"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM drafts WHERE id = '{danasDraft.Id}' AND proposal::text LIKE '%{cleosUse}%'"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM image_references WHERE holder_kind = 'draft' AND draft_id = '{danasDraft.Id}' AND use_id = '{cleosUse}'"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM submission_revisions WHERE submission_id = '{cleosSubmission}' AND proposal::text LIKE '%{logo.Id}%'"));

        // Reversing the decision reveals Cleo's image; approving Cleo's edit keeps her use and creates no copy.
        await admin.ReverseAsync(decision);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(cleosUse!));
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(logo.Id));
        var uses = await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses");
        await admin.ApproveAsync(cleosSubmission, 1);
        Assert.Equal(cleosUse, (await rhea.RecordAsync(cleos))["coverImageId"]!.GetValue<string>());
        Assert.Equal(uses, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM image_uses"));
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
