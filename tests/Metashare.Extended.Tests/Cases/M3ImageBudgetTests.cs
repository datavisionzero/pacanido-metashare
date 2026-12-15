using System.Net;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-17, image part: a member's uploads, drafts, and unpublished submissions hold at most 1 GB of optimized images.
/// Byte-identical files count once, the refusal names the limit and the usage, and discarding work returns capacity.
/// Most of the budget is seeded as one large file record, because uploading a gigabyte would only slow the test down;
/// the accounting reads sizes from the same table either way.
/// </summary>
public sealed class M3ImageBudgetTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private const long Budget = 1L << 30;

    [Fact]
    [Trait("Case", "M2-17")]
    public async Task Unpublished_images_are_limited_to_1_gb_counting_identical_files_once()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");

        var bytes = TestImages.Jpeg(1600, 900);
        var first = await carla.UploadAsync(bytes);
        await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Budget draft", "new-1", [first.Id]));
        var firstSize = first.Bytes + first.Thumbnail!.Bytes;

        // Carla's other unpublished work fills the budget up to a few kilobytes.
        const string seededUse = "SeededBudgetUse0000001";
        var seededSize = (int)(Budget - firstSize - 1024);
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO image_files (sha256, byte_size, width, height, created_at) VALUES ('{new string('a', 64)}', {seededSize}, 2560, 1440, now());
            INSERT INTO image_uses (id, file_sha256, purpose, uploaded_by, created_at) VALUES ('{seededUse}', '{new string('a', 64)}', 'video', '{carla.Id()}', now());
            INSERT INTO image_references (use_id, holder_kind, member_id, expires_at) VALUES ('{seededUse}', 'upload', '{carla.Id()}', '2027-03-02T09:00:00Z');
            """);

        // The same bytes again are the same file, so they fit; a new file does not.
        var again = await carla.UploadAsync(bytes);
        Assert.NotEqual(first.Id, again.Id);
        await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Same still again", "new-1", [again.Id]));
        var keys = await images.StoredKeysAsync();
        var refused = await carla.FailUploadAsync(TestImages.Png(1600, 900), HttpStatusCode.Conflict);
        Assert.Equal("limit_reached", refused.Code);
        Assert.Equal("unpublished_images", refused.Details!["limit"].GetString());
        Assert.Equal(Budget, refused.Details["maximum"].GetInt64());
        Assert.Equal(Budget - 1024, refused.Details["usage"].GetInt64());
        Assert.Contains("1,024.0 MB", refused.Message, StringComparison.Ordinal);
        Assert.Equal(keys.Order(), (await images.StoredKeysAsync()).Order());

        // Another member's budget is separate, and profile pictures do not count.
        await cleo.UploadAsync(TestImages.Png(1600, 900));
        using (var picture = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(400, 400)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }

        // Discarding the large upload returns capacity at once.
        using (var discarded = await carla.SendAsync(HttpMethod.Delete, $"/api/web/images/{seededUse}"))
        {
            Assert.True(discarded.IsSuccessStatusCode);
        }
        await carla.UploadAsync(TestImages.Png(1600, 900));
    }
    [Fact]
    [Trait("Case", "M2-17")]
    [Trait("Case", "M3-16")]
    public async Task An_image_removed_from_a_saved_draft_stops_counting_at_once_and_an_unsaved_upload_counts_until_discarded_or_its_hold_ends()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        async Task<long> UsageAsync() =>
            (await carla.GetAsync<System.Text.Json.Nodes.JsonObject>("/api/web/contributions/limits"))["unpublishedImages"]!["usage"]!.GetValue<long>();
        static long SizeOf(UploadedImageDto image) => image.Bytes + image.Thumbnail!.Bytes;

        // An upload counts at once and still once when a draft holds it.
        var kept = await carla.UploadAsync(TestImages.Jpeg(1600, 900));
        Assert.Equal(SizeOf(kept), await UsageAsync());
        var draft = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Budget draft", "new-1", [kept.Id]));
        Assert.Equal(SizeOf(kept), await UsageAsync());

        // Saving the draft without the image ends its last hold at once.
        using (var saved = await carla.SendAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = draft.Version, items = new[] { ImageScenario.VideoWithImages("Budget draft", "new-1", []) } }))
        {
            await MemberClient.Expect(saved, HttpStatusCode.OK);
        }
        Assert.Equal(0L, await UsageAsync());

        // An upload that never reached a draft counts until it is discarded ...
        var loose = await carla.UploadAsync(TestImages.Png(1200, 700));
        Assert.Equal(SizeOf(loose), await UsageAsync());
        using (var discarded = await carla.SendAsync(HttpMethod.Delete, $"/api/web/images/{loose.Id}"))
        {
            Assert.True(discarded.IsSuccessStatusCode);
        }
        Assert.Equal(0L, await UsageAsync());

        // ... or until its 24-hour hold ends.
        var forgotten = await carla.UploadAsync(TestImages.Png(1000, 600));
        Assert.Equal(SizeOf(forgotten), await UsageAsync());
        share.Clock.Advance(TimeSpan.FromHours(25));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await UsageAsync());
    }

    [Fact]
    [Trait("Case", "M2-17")]
    [Trait("Case", "M3-16")]
    public async Task Draft_creation_draft_saves_and_revisions_that_grow_usage_past_the_budget_are_refused_and_change_nothing()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        static long SizeOf(UploadedImageDto image) => image.Bytes + image.Thumbnail!.Bytes;

        // A draft with an image and a pending submission without one, while capacity is plentiful.
        var drafted = await carla.UploadAsync(TestImages.Jpeg(1500, 800));
        var toSubmit = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Submitted at the limit", "new-1", [drafted.Id]));
        var pending = await carla.SubmitForReviewAsync(ImageScenario.VideoWithImages("Pending without images", "new-1", []));
        var empty = await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Empty draft", "new-1", []));

        // Two uploads whose 24-hour holds end: they no longer count, but Carla may still use her own uploads.
        var late = await carla.UploadAsync(TestImages.Png(1400, 800));
        var later = await carla.UploadAsync(TestImages.Png(1300, 700));
        await share.AdvanceAsync(TimeSpan.FromHours(25), carla, admin);
        await share.RunDueActionsAsync();

        // Other unpublished work takes the rest of the budget and 1 KB more, so the usage is already past it.
        const string seededUse = "SeededBudgetUse0000002";
        var seededSize = (int)(Budget - SizeOf(drafted) + 1024);
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO image_files (sha256, byte_size, width, height, created_at) VALUES ('{new string('b', 64)}', {seededSize}, 2560, 1440, now());
            INSERT INTO image_uses (id, file_sha256, purpose, uploaded_by, created_at) VALUES ('{seededUse}', '{new string('b', 64)}', 'video', '{carla.Id()}', now());
            INSERT INTO image_references (use_id, holder_kind, member_id, expires_at)
            VALUES ('{seededUse}', 'upload', '{carla.Id()}', '{share.Clock.GetUtcNow().AddDays(10):O}');
            """);
        var usage = Budget + 1024;
        void AssertRefused(ErrorDto error)
        {
            Assert.Equal("limit_reached", error.Code);
            Assert.Equal(("unpublished_images", Budget, usage),
                (error.Details!["limit"].GetString(), error.Details["maximum"].GetInt64(), error.Details["usage"].GetInt64()));
        }
        async Task<(long Drafts, long Revisions)> CountsAsync() => (
            await ReviewScenario.CountAsync(share, "SELECT count(*) FROM drafts"),
            await ReviewScenario.CountAsync(share, "SELECT count(*) FROM submission_revisions"));
        var before = await CountsAsync();

        // A new draft with an image that no longer counts grows the usage and is refused.
        AssertRefused(await carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { ImageScenario.VideoWithImages("Too much", "new-1", [late.Id]) } }, HttpStatusCode.Conflict));

        // Saving an existing draft with that image is refused, and the draft keeps its version and content.
        AssertRefused(await carla.FailAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{empty.Id}",
            new { version = empty.Version, items = new[] { ImageScenario.VideoWithImages("Empty draft", "new-1", [late.Id]) } }, HttpStatusCode.Conflict));
        var unchanged = await carla.GetAsync<DraftDto>($"/api/web/contributions/drafts/{empty.Id}");
        Assert.Equal(empty.Version, unchanged.Version);
        Assert.DoesNotContain(late.Id, System.Text.Json.JsonSerializer.Serialize(unchanged), StringComparison.Ordinal);

        // A revision of the pending submission that adds the other image is refused, and revision 1 stays current.
        var revised = new[] { ImageScenario.VideoWithImages("Pending without images", "new-1", [later.Id]) };
        var preview = await carla.PreviewRevisionAsync(pending, 1, revised);
        AssertRefused(await carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{pending}/revise",
            new { revision = 1, items = revised, previewToken = preview["previewToken"]!.GetValue<string>() }, HttpStatusCode.Conflict));
        Assert.Equal(before, await CountsAsync());
        Assert.Equal(1, await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT current_revision FROM submissions WHERE id = '{pending}'"));

        // Submitting a draft moves its images to the submission without growing the usage, so it passes past the budget.
        var submitted = await carla.PreviewAndSubmitAsync(toSubmit);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Equal(usage, (await carla.GetAsync<System.Text.Json.Nodes.JsonObject>("/api/web/contributions/limits"))["unpublishedImages"]!["usage"]!.GetValue<long>());
    }
}
