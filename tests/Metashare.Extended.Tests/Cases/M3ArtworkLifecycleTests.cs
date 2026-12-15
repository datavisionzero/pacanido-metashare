using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Images;
using Metashare.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-16: switching artwork off and on again, and deleting stored files once nothing needs them. Artwork cannot be
/// switched off while a rule requires it; switching it off cancels the automatic approval of pending image changes,
/// stops delivery, and keeps every stored file and the logo; switching it on restores delivery with restrictions intact.
/// A file is deleted only 30 days after its last reference ended, a new reference within the delay keeps it, revisions
/// keep replaced images, and replaced or removed profile pictures leave storage at once.
/// </summary>
public sealed class M3ArtworkLifecycleTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private sealed class TestRequirements : IArtworkRequirementSource
    {
        public List<ArtworkRequirement> Active { get; } = [];

        public Task<IReadOnlyList<ArtworkRequirement>> ActiveAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ArtworkRequirement>>([.. Active]);
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task Switching_artwork_off_and_on_keeps_files_and_restrictions_and_cancels_automatic_image_approvals()
    {
        var requirements = new TestRequirements();
        await using var images = await ImageShare.StartAsync(postgres, storage, services => services.AddSingleton<IArtworkRequirementSource>(requirements));
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using (var logo = await admin.SendImageAsync(HttpMethod.Put, "/api/web/admin/share-logo", TestImages.Png(400, 200), "image/png"))
        {
            await MemberClient.Expect(logo, HttpStatusCode.OK);
        }

        var shown = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var concealed = await carla.UploadAsync(TestImages.Png(640, 360));
        var video = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Lantern walk", shown.Id, concealed.Id);
        await admin.SetVisibilityAsync(concealed.Id, hidden: true);
        using (var picture = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(500, 500)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }
        var pictureId = (await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;

        await admin.EnableAutomaticApprovalAsync(24);
        var pending = await carla.UploadAsync(TestImages.Jpeg(900, 600));
        var imageChange = (await carla.PreviewAndSubmitAsync(await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Paper boats", "new-1", [pending.Id])))).SubmissionId!.Value;
        var plainChange = (await carla.PreviewAndSubmitAsync(await carla.CreateDraftAsync(CatalogScenario.NewVideo("Quiet lane")))).SubmissionId!.Value;
        foreach (var id in new[] { imageChange, plainChange })
        {
            Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));
        }

        // A rule that requires artwork blocks the switch, and the preview names it and the open image change.
        requirements.Active.Add(new ArtworkRequirement("video.cover", "the video cover requirement of the default profile"));
        var blocked = await admin.GetAsync<JsonObject>("/api/web/admin/artwork/disable-preview");
        Assert.False(blocked["canDisable"]!.GetValue<bool>());
        Assert.Equal("video.cover", blocked["blockingRequirements"]![0]!["key"]!.GetValue<string>());
        var change = blocked["pendingImageChanges"]!.AsArray().Single()!;
        Assert.Equal(imageChange, change["submissionId"]!.GetValue<Guid>());
        Assert.True(change["automaticApprovalScheduled"]!.GetValue<bool>());
        await carla.FailAsync(HttpMethod.Get, "/api/web/admin/artwork/disable-preview", null, HttpStatusCode.Forbidden);
        using (var refused = await admin.PatchSettingsAsync(new() { ["artwork.enabled"] = false }))
        {
            Assert.Contains((await MemberClient.ReadError(refused, HttpStatusCode.UnprocessableEntity)).Fields!, f => f.Code == "artwork_required");
        }
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(shown.Id));

        requirements.Active.Clear();
        Assert.True((await admin.GetAsync<JsonObject>("/api/web/admin/artwork/disable-preview"))["canDisable"]!.GetValue<bool>());
        var keysBefore = await images.StoredKeysAsync();
        await admin.SetArtworkAsync(false);

        // The image change loses its timer and waits for a person; the other submission keeps its timer.
        Assert.Equal("artwork_disabled", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT manual_review_requirement FROM submissions WHERE id = '{imageChange}'"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{imageChange}' AND auto_approve_at IS NOT NULL"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{plainChange}' AND auto_approve_at IS NOT NULL AND manual_review_requirement IS NULL"));

        // Delivery stops, uploads are refused, records read without artwork; files, the logo, and profile pictures stay.
        foreach (var member in new[] { rhea, carla, admin })
        {
            Assert.Equal(HttpStatusCode.NotFound, await member.ImageStatusAsync(shown.Id));
            Assert.Equal(HttpStatusCode.NotFound, await member.ImageStatusAsync(shown.Id, thumbnail: true));
        }
        Assert.Equal("artwork_disabled", (await carla.FailUploadAsync(TestImages.Jpeg(800, 600), HttpStatusCode.Conflict)).Code);
        var withoutArtwork = await rhea.RecordAsync(video);
        Assert.Null(withoutArtwork["imageIds"]);
        Assert.Null(withoutArtwork["coverImageId"]);
        Assert.Equal("Lantern walk", withoutArtwork["title"]!.GetValue<string>());
        Assert.Equal(keysBefore.Order(), (await images.StoredKeysAsync()).Order());
        using (var logo = await share.NewMember().Http.GetAsync("/api/web/share/logo"))
        {
            Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(pictureId));

        // An image edit cannot be submitted while artwork is off.
        var revision = (await carla.GetAsync<JsonObject>($"/api/web/records/{video}"))["revision"]!.GetValue<int>();
        var edited = (await carla.RecordAsync(video)).DeepClone().AsObject();
        edited["imageIds"] = new JsonArray(pending.Id);
        var editDraft = await carla.CreateDraftAsync(CatalogScenario.EditVideo(video, revision, edited));
        Assert.Contains((await carla.PreviewAsync(editDraft)).Errors, e => e.Code == "artwork_disabled");

        // Switching artwork on restores delivery under the same checks: the hidden use stays hidden, the flag stays.
        await admin.SetArtworkAsync(true);
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(shown.Id));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(concealed.Id));
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(concealed.Id));
        var restored = await rhea.RecordAsync(video);
        Assert.Equal([shown.Id], restored["imageIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal("artwork_disabled", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT manual_review_requirement FROM submissions WHERE id = '{imageChange}'"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{imageChange}' AND auto_approve_at IS NOT NULL"));
        // The unpublished image of the pending change is still private to its author and reviewers.
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(pending.Id));
        Assert.Equal(HttpStatusCode.OK, await carla.ImageStatusAsync(pending.Id));
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(pending.Id));
        // Its former approval time passes without publication; the change waits for a person.
        share.Clock.Advance(TimeSpan.FromHours(25));
        await share.RunDueActionsAsync();
        Assert.StartsWith("pending/", await ReviewScenario.SubmissionStateAsync(share, imageChange), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task A_file_is_deleted_only_30_days_after_its_last_reference_ended()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var bytes = TestImages.Jpeg(1024, 576);

        var upload = await carla.UploadAsync(bytes);
        var sha = await FileOfAsync(share, upload.Id);
        Assert.Equal(2, await StoredCountAsync(images, sha));

        // The unused upload's hold ends after a day; the file is marked but stays for 30 days.
        await AdvanceAndRunAsync(share, TimeSpan.FromHours(25));
        var marked = await UnreferencedSinceAsync(share, sha);
        Assert.NotNull(marked);
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(29));
        Assert.Equal(2, await StoredCountAsync(images, sha));

        // A new reference within the delay keeps the file past the original deadline and restarts the delay.
        await carla.SignInAsync("carla");
        var again = await carla.UploadAsync(bytes);
        Assert.Equal(sha, await FileOfAsync(share, again.Id));
        await AdvanceAndRunAsync(share, TimeSpan.FromHours(1));
        Assert.Null(await UnreferencedSinceAsync(share, sha));
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(2));
        Assert.Equal(2, await StoredCountAsync(images, sha));
        Assert.True(await UnreferencedSinceAsync(share, sha) > marked);
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(29));
        Assert.Equal(2, await StoredCountAsync(images, sha));

        await AdvanceAndRunAsync(share, TimeSpan.FromDays(2));
        Assert.Equal(0, await StoredCountAsync(images, sha));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_files WHERE sha256 = '{sha}'"));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_uses WHERE file_sha256 = '{sha}'"));
        await carla.SignInAsync("carla");
        Assert.Equal(HttpStatusCode.NotFound, await carla.ImageStatusAsync(again.Id));
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task A_reference_written_while_the_cleanup_deletes_its_file_keeps_the_file()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var upload = await carla.UploadAsync(TestImages.Jpeg(1024, 576));
        var sha = await FileOfAsync(share, upload.Id);
        var uploader = (await DatabaseSnapshot.ScalarAsync<Guid?>(share.Database, $"SELECT uploaded_by FROM image_uses WHERE id = '{upload.Id}'"))!.Value;

        // The hold ends and the file has been without a reference for longer than the delay.
        await AdvanceAndRunAsync(share, TimeSpan.FromHours(25));
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE image_files SET unreferenced_since = unreferenced_since - interval '31 days' WHERE sha256 = '{sha}'");

        // The uploader references her own use again (as a draft save does) while the cleanup runs, and commits after
        // the cleanup has started. The cleanup must wait for the writer and then keep the file.
        await using var writer = new NpgsqlConnection(share.Database.ConnectionString);
        await writer.OpenAsync();
        await using var transaction = await writer.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand(
            $"INSERT INTO image_references (use_id, holder_kind, member_id, expires_at) VALUES ('{upload.Id}', 'upload', '{uploader}', now() + interval '1 day')",
            writer, transaction))
        {
            await insert.ExecuteNonQueryAsync();
        }
        share.Clock.Advance(TimeSpan.FromHours(1));
        var cleanup = share.RunDueActionsAsync();
        await Task.Delay(TimeSpan.FromSeconds(2));
        await transaction.CommitAsync();
        await cleanup;

        Assert.Equal(2, await StoredCountAsync(images, sha));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_uses WHERE id = '{upload.Id}'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_references WHERE use_id = '{upload.Id}'"));
        Assert.Null(await UnreferencedSinceAsync(share, sha));
        Assert.Equal(HttpStatusCode.OK, await carla.ImageStatusAsync(upload.Id));
    }

    [Fact]
    [Trait("Case", "M3-21")]
    public async Task The_unknown_object_sweep_waits_for_an_upload_of_the_same_bytes_and_keeps_its_objects()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var bytes = TestImages.Jpeg(1024, 576);
        var first = await admin.UploadAsync(bytes);
        var sha = await FileOfAsync(share, first.Id);

        // The objects lost their row (as after a failed transaction) and have been unknown for longer than the delay.
        await M2Scenario.ExecuteAsync(share.Database, $"DELETE FROM image_files WHERE sha256 = '{sha}'");
        var seen = share.Clock.GetUtcNow().AddDays(-40).ToString("O");
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO image_storage_orphans (object_key, first_seen_at)
            VALUES ('{ImageKeys.Image(sha)}', '{seen}'), ('{ImageKeys.Thumbnail(sha)}', '{seen}')
            """);

        // An upload of the same bytes has written its row and objects but not committed when the sweep runs.
        await using (var writer = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await writer.OpenAsync();
            await using var transaction = await writer.BeginTransactionAsync();
            await using (var insert = new NpgsqlCommand($"""
                SELECT pg_advisory_xact_lock(1701, hashtext('{sha}'));
                INSERT INTO image_files (sha256, byte_size, width, height, thumbnail_size, thumbnail_width, thumbnail_height, created_at)
                VALUES ('{sha}', 1, 1024, 576, 1, 400, 225, now())
                """, writer, transaction))
            {
                await insert.ExecuteNonQueryAsync();
            }
            share.Clock.Advance(TimeSpan.FromDays(1));
            var sweep = share.RunDueActionsAsync();
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.False(sweep.IsCompleted);
            await transaction.CommitAsync();
            await sweep;
        }
        Assert.Equal(2, await StoredCountAsync(images, sha));
        // The next sweep sees the objects explained by the committed row and forgets them.
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(1));
        Assert.Equal(2, await StoredCountAsync(images, sha));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM image_storage_orphans"));

        // The upload path takes the same lock before it writes the row.
        await using (var holder = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await holder.OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var lockFile = new NpgsqlCommand($"SELECT pg_advisory_xact_lock(1701, hashtext('{sha}'))", holder, transaction))
            {
                await lockFile.ExecuteNonQueryAsync();
            }
            var upload = admin.UploadAsync(bytes);
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.False(upload.IsCompleted);
            await transaction.RollbackAsync();
            Assert.Equal(sha, await FileOfAsync(share, (await upload).Id));
        }
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task Retained_revisions_keep_replaced_images_and_drafts_keep_their_images()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        var first = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var video = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Tidal flats", first.Id);
        var second = await carla.UploadAsync(TestImages.Png(1280, 720));
        var revision = (await carla.GetAsync<JsonObject>($"/api/web/records/{video}"))["revision"]!.GetValue<int>();
        var replaced = (await carla.RecordAsync(video)).DeepClone().AsObject();
        replaced["imageIds"] = new JsonArray(second.Id);
        replaced.Remove("coverImageId");
        var submitted = await carla.PreviewAndSubmitAsync(await carla.CreateDraftAsync(CatalogScenario.EditVideo(video, revision, replaced)));
        await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        Assert.Equal(second.Id, (await rhea.RecordAsync(video))["coverImageId"]!.GetValue<string>());

        // A draft keeps its image while it lives, beyond the upload hold.
        var drafted = await carla.UploadAsync(TestImages.Jpeg(700, 700));
        await carla.CreateDraftAsync(ImageScenario.VideoWithImages("Still drafting", "new-1", [drafted.Id]));
        var firstSha = await FileOfAsync(share, first.Id);
        var draftedSha = await FileOfAsync(share, drafted.Id);
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(2));
        Assert.Null(await UnreferencedSinceAsync(share, draftedSha));

        // The replaced image stays while the revision history retains revision 1, and only reviewers can open it.
        await rhea.SignInAsync("rhea");
        await admin.SignInAsync(ShareScenario.AdministratorName);
        Assert.Equal(2, await StoredCountAsync(images, firstSha));
        Assert.Null(await UnreferencedSinceAsync(share, firstSha));
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(first.Id));
        Assert.Equal(HttpStatusCode.OK, await admin.ImageStatusAsync(first.Id));
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(second.Id));

        // The draft is deleted after its 30 days; its image follows 30 days later. Around the same time the history
        // removes the detailed data of revision 1 and of the approvals (decision record 0020), so the replaced image
        // loses its last reference and follows after the same delay; the current image stays.
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(29));
        await AdvanceAndRunAsync(share, TimeSpan.FromHours(1));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM drafts"));
        Assert.NotNull(await UnreferencedSinceAsync(share, draftedSha));
        Assert.Equal(2, await StoredCountAsync(images, draftedSha));
        Assert.Equal(2, await StoredCountAsync(images, firstSha));
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(31));
        Assert.Equal(0, await StoredCountAsync(images, draftedSha));
        Assert.Equal(0, await StoredCountAsync(images, firstSha));
        await rhea.SignInAsync("rhea");
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(second.Id));
        Assert.Equal(second.Id, (await rhea.RecordAsync(video))["coverImageId"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task A_submission_holds_its_images_until_the_submission_or_its_approval_details_expire()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        // Rejected: the submission alone holds the image once the upload hold ends.
        var rejectedImage = await carla.UploadAsync(TestImages.Jpeg(900, 600));
        var rejected = await carla.SubmitForReviewAsync(ImageScenario.VideoWithImages("Rejected harbor", "new-1", [rejectedImage.Id]));
        await admin.RejectAsync(rejected, 1);

        // Approved: revision 1 used an image that revision 2 replaced, so only the submission's revision 1 holds it.
        var replaced = await carla.UploadAsync(TestImages.Jpeg(1000, 600));
        var kept = await carla.UploadAsync(TestImages.Png(1000, 600));
        var approved = await carla.SubmitForReviewAsync(ImageScenario.VideoWithImages("Approved harbor", "new-1", [replaced.Id]));
        await carla.ReviseAsync(approved, 1, ImageScenario.VideoWithImages("Approved harbor", "new-1", [kept.Id]));
        await admin.ApproveAsync(approved, 2);
        var (rejectedSha, replacedSha, keptSha) = (await FileOfAsync(share, rejectedImage.Id), await FileOfAsync(share, replaced.Id), await FileOfAsync(share, kept.Id));
        async Task<long> HoldersAsync(string useId, string kind) => await ReviewScenario.CountAsync(share,
            $"SELECT count(*) FROM image_references WHERE use_id = '{useId}' AND holder_kind = '{kind}'");

        // After the upload holds end, the submissions keep both files and nobody else holds them.
        await AdvanceAndRunAsync(share, TimeSpan.FromHours(25));
        Assert.Equal((1L, 1L), (await HoldersAsync(rejectedImage.Id, "submission"), await HoldersAsync(replaced.Id, "submission")));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share,
            $"SELECT count(*) FROM image_references WHERE use_id IN ('{rejectedImage.Id}', '{replaced.Id}') AND holder_kind <> 'submission'"));
        Assert.Null(await UnreferencedSinceAsync(share, rejectedSha));
        Assert.Null(await UnreferencedSinceAsync(share, replacedSha));
        // The author and reviewers may open them; a Reader may not.
        await carla.SignInAsync("carla");
        await admin.SignInAsync(ShareScenario.AdministratorName);
        await rhea.SignInAsync("rhea");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NotFound),
            (await carla.ImageStatusAsync(rejectedImage.Id), await admin.ImageStatusAsync(replaced.Id), await rhea.ImageStatusAsync(replaced.Id)));

        // Thirty days after the decisions the rejected submission is deleted and the approval's details expire, so
        // both submission references end; the files are marked and still stored.
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(29));
        await AdvanceAndRunAsync(share, TimeSpan.FromHours(1));
        Assert.Equal((0L, 0L), (await HoldersAsync(rejectedImage.Id, "submission"), await HoldersAsync(replaced.Id, "submission")));
        Assert.NotNull(await UnreferencedSinceAsync(share, rejectedSha));
        Assert.NotNull(await UnreferencedSinceAsync(share, replacedSha));
        Assert.Equal((2, 2), (await StoredCountAsync(images, rejectedSha), await StoredCountAsync(images, replacedSha)));

        // Thirty days later both files leave storage; the published image stays.
        await AdvanceAndRunAsync(share, TimeSpan.FromDays(31));
        Assert.Equal((0, 0, 2), (await StoredCountAsync(images, rejectedSha), await StoredCountAsync(images, replacedSha),
            await StoredCountAsync(images, keptSha)));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{rejected}'"));
    }

    [Fact]
    [Trait("Case", "M3-16")]
    public async Task Replaced_and_removed_profile_pictures_leave_storage_at_once()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");

        var firstId = await SetPictureAsync(carla, TestImages.Jpeg(600, 600));
        var firstSha = await FileOfAsync(share, firstId);
        Assert.Equal(1, await StoredCountAsync(images, firstSha));

        var secondId = await SetPictureAsync(carla, TestImages.Png(480, 480));
        var secondSha = await FileOfAsync(share, secondId);
        Assert.Equal(0, await StoredCountAsync(images, firstSha));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM image_files WHERE sha256 = '{firstSha}'"));
        Assert.Equal(HttpStatusCode.NotFound, await admin.ImageStatusAsync(firstId));
        Assert.Equal(1, await StoredCountAsync(images, secondSha));

        using (var removed = await carla.SendAsync(HttpMethod.Delete, "/api/web/account/picture"))
        {
            Assert.True(removed.IsSuccessStatusCode);
        }
        Assert.Equal(0, await StoredCountAsync(images, secondSha));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM image_files"));
        Assert.Null((await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId);
        Assert.Equal(HttpStatusCode.NotFound, await admin.ImageStatusAsync(secondId));
    }

    private static async Task<string> SetPictureAsync(MemberClient member, byte[] bytes)
    {
        using var response = await member.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", bytes);
        return (await MemberClient.Read<ProfilePictureDto>(response)).ImageId!;
    }

    private static async Task AdvanceAndRunAsync(TestShare share, TimeSpan by)
    {
        share.Clock.Advance(by);
        await share.RunDueActionsAsync();
    }

    private static async Task<string> FileOfAsync(TestShare share, string useId) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT file_sha256 FROM image_uses WHERE id = '{useId}'"))!;

    private static Task<DateTime?> UnreferencedSinceAsync(TestShare share, string sha) =>
        DatabaseSnapshot.ScalarAsync<DateTime?>(share.Database, $"SELECT unreferenced_since FROM image_files WHERE sha256 = '{sha}'");

    /// <summary>The number of stored objects of a file: the optimized image and, for catalog images, its thumbnail.</summary>
    private static async Task<int> StoredCountAsync(ImageShare images, string sha) =>
        (await images.StoredKeysAsync()).Count(k => k.Contains(sha, StringComparison.Ordinal));
}
