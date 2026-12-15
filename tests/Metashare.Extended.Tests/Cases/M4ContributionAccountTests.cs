using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The member's own limits and restrictions at the Contribution API entry point, the parts of M2 that waited for it:
/// the limits on unpublished work refuse with limit and usage and keep existing work (M2-17), a full acknowledgment
/// restriction and required 2FA enrollment refuse every request with the way out (M2-05, M2-02), and an overlapping
/// draft is named to its author and replaced only on request (M2-08).
/// </summary>
public sealed class M4ContributionAccountTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private static int _names;

    private static JsonObject Tag() => ApiItems.Proposal(Item());

    private static JsonObject Item(string reference = "t") =>
        ApiItems.Create(reference, "tag", new { name = $"Harbor tag {Interlocked.Increment(ref _names):D4}" });

    [Fact]
    [Trait("Case", "M2-17")]
    [Trait("Case", "M4-10")]
    public async Task The_limits_on_unpublished_work_refuse_api_writes_with_limit_and_usage_and_keep_existing_work()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        await admin.UpdateSettingsAsync(new JsonObject { ["contributions.max_open_submissions"] = 2 });

        // Discovery reports the capacity before any work starts.
        var capacity = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json["capacity"]!;
        Assert.Equal((2, 0, 2), Usage(capacity["openSubmissions"]));
        Assert.Equal((50, 0, 50), Usage(capacity["drafts"]));
        Assert.Equal(100, capacity["recordsPerSubmission"]!.GetValue<int>());
        Assert.Equal(1L << 30, capacity["unpublishedImageBytes"]!["maximum"]!.GetValue<long>());

        // Two open submissions fill the lowered limit; the third proposal and a waiting draft are refused with both numbers.
        var first = (await client.PostAsync("proposals", Tag())).Expect(HttpStatusCode.Created).SubmissionId();
        (await client.PostAsync("proposals", Tag())).Expect(HttpStatusCode.Created);
        AssertLimit(await client.PostAsync("proposals", Tag()), "open_submissions", 2, 2);
        var draft = (await client.PostAsync("drafts", Tag())).Expect(HttpStatusCode.Created).Json;
        AssertLimit(await client.PostAsync($"drafts/{draft.Str("id")}/submit", new { version = 1 }), "open_submissions", 2, 2);
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));
        (await client.GetAsync($"drafts/{draft.Str("id")}")).Expect(HttpStatusCode.OK);

        // A revision is not a new submission, and a withdrawal returns capacity at once.
        (await client.PostAsync($"submissions/{first}/revisions", new { revision = 1, items = new[] { ApiItems.Patch("t", new { name = "Harbor tag revised" }) } }))
            .Expect(HttpStatusCode.OK);
        (await client.PostAsync($"submissions/{first}/withdraw", new { revision = 2 })).Expect(HttpStatusCode.OK);
        (await client.PostAsync($"drafts/{draft.Str("id")}/submit", new { version = 1 })).Expect(HttpStatusCode.Created);
        Assert.Equal((2, 2, 0), Usage((await client.GetAsync("capabilities")).Json["capacity"]!["openSubmissions"]));

        // 101 records in one proposal are refused naming the limit; nothing is stored.
        await admin.UpdateSettingsAsync(new JsonObject { ["contributions.max_open_submissions"] = 20 });
        var tooMany = ApiItems.Proposal([.. Enumerable.Range(0, 101).Select(i => Item($"t{i}"))]);
        AssertLimit(await client.PostAsync("proposals", tooMany), "records_per_submission", 100, 101);
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));

        // Fifty private drafts, then a refusal that leaves all fifty untouched; a discard frees one.
        var drafts = new List<string>();
        for (var i = 0; i < 50; i++)
        {
            drafts.Add((await client.PostAsync("drafts", Tag())).Expect(HttpStatusCode.Created).Json.Str("id"));
        }
        AssertLimit(await client.PostAsync("drafts", Tag()), "drafts", 50, 50);
        Assert.Equal(50L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM drafts"));
        Assert.Equal((50, 50, 0), Usage((await client.GetAsync("capabilities")).Json["capacity"]!["drafts"]));
        (await client.SendAsync(HttpMethod.Delete, $"drafts/{drafts[0]}?version=1", null)).Expect(HttpStatusCode.NoContent);
        (await client.PostAsync("drafts", Tag())).Expect(HttpStatusCode.Created);
    }

    [Fact]
    [Trait("Case", "M2-17")]
    public async Task An_api_upload_past_the_unpublished_image_budget_is_refused_with_limit_and_usage()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        var upload = (await client.UploadAsync(TestImages.Jpeg(1600, 900))).Expect(HttpStatusCode.Created).Json;
        var used = upload["budget"]!["usage"]!.GetValue<long>();

        // Carla's other unpublished work fills the 1 GiB budget up to one kilobyte, as in M3ImageBudgetTests: uploading a
        // gigabyte would only slow the test down.
        const long budget = 1L << 30;
        const string seededUse = "SeededApiBudgetUse0001";
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO image_files (sha256, byte_size, width, height, created_at) VALUES ('{new string('b', 64)}', {budget - used - 1024}, 2560, 1440, now());
            INSERT INTO image_uses (id, file_sha256, purpose, uploaded_by, created_at) VALUES ('{seededUse}', '{new string('b', 64)}', 'video', '{carla.Id()}', now());
            INSERT INTO image_references (use_id, holder_kind, member_id, expires_at) VALUES ('{seededUse}', 'upload', '{carla.Id()}', '2027-03-02T09:00:00Z');
            """);
        var bytes = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json["capacity"]!["unpublishedImageBytes"]!;
        Assert.Equal((budget, budget - 1024), (bytes["maximum"]!.GetValue<long>(), bytes["usage"]!.GetValue<long>()));

        var keys = await images.StoredKeysAsync();
        var refused = (await client.UploadAsync(TestImages.Png(1600, 900))).Expect(HttpStatusCode.Conflict, "limit_reached");
        Assert.Equal(("unpublished_images", budget, budget - 1024), Details(refused));
        Assert.Equal(keys.Order(), (await images.StoredKeysAsync()).Order());

        // Deleting the large upload through the API returns the capacity at once.
        (await client.SendAsync(HttpMethod.Delete, $"images/{seededUse}", null)).Expect(HttpStatusCode.NoContent);
        (await client.UploadAsync(TestImages.Png(1600, 900))).Expect(HttpStatusCode.Created);
    }

    [Fact]
    [Trait("Case", "M2-17")]
    [Trait("Case", "M3-16")]
    [Trait("Case", "M4-10")]
    public async Task An_api_proposal_draft_or_revision_that_grows_image_usage_past_the_budget_is_refused_and_changes_nothing()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        var videos = new List<string>();
        foreach (var title in new[] { "Harbor at dawn", "Quarry lights", "Orchard in winter" })
        {
            videos.Add((await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title })))["v"]);
        }

        // A pending submission and a draft without images, while capacity is plentiful.
        var pending = (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Edit(videos[1], "video", 1, new { description = "Lights over the quarry." }))))
            .Expect(HttpStatusCode.Created).SubmissionId();
        var draft = (await client.PostAsync("drafts", ApiItems.Proposal(ApiItems.Edit(videos[2], "video", 1, new { description = "Snow on the orchard." }))))
            .Expect(HttpStatusCode.Created).Json.Str("id");

        // Three uploads whose 24-hour holds end: they no longer count, but Carla may still use her own uploads, so using
        // one of them grows the usage again.
        var late = new List<string>();
        foreach (var (width, height) in new[] { (1500, 800), (1400, 800), (1300, 700) })
        {
            late.Add((await client.UploadAsync(TestImages.Png(width, height))).Expect(HttpStatusCode.Created).Json.Str("id"));
        }
        await share.AdvanceAsync(TimeSpan.FromHours(25), carla, admin);
        await share.RunDueActionsAsync();
        Assert.Equal(0L, (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json["capacity"]!["unpublishedImageBytes"]!["usage"]!.GetValue<long>());

        // Other unpublished work fills the budget up to one kilobyte (arranged by SQL, as in M3ImageBudgetTests).
        const long budget = 1L << 30;
        const string seededUse = "SeededApiBudgetUse0002";
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO image_files (sha256, byte_size, width, height, created_at) VALUES ('{new string('c', 64)}', {budget - 1024}, 2560, 1440, now());
            INSERT INTO image_uses (id, file_sha256, purpose, uploaded_by, created_at) VALUES ('{seededUse}', '{new string('c', 64)}', 'video', '{carla.Id()}', now());
            INSERT INTO image_references (use_id, holder_kind, member_id, expires_at)
            VALUES ('{seededUse}', 'upload', '{carla.Id()}', '{share.Clock.GetUtcNow().AddDays(10):O}');
            """);
        async Task<(long Submissions, long Revisions, long Drafts, int DraftVersion)> StateAsync() => (
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"),
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submission_revisions"),
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM drafts"),
            (await client.GetAsync($"drafts/{draft}")).Expect(HttpStatusCode.OK).Json["version"]!.GetValue<int>());
        var before = await StateAsync();
        var withImage = ApiItems.Edit(videos[0], "video", 1, new { coverImageId = late[0], imageIds = new[] { late[0] } });

        // A direct proposal, a new draft, a draft update, and a revision that each add an image past the budget are refused
        // with the limit and the usage before the write, and none of them stores anything.
        Assert.Equal(("unpublished_images", budget, budget - 1024),
            Details((await client.PostAsync("proposals", ApiItems.Proposal(withImage.DeepClone().AsObject()))).Expect(HttpStatusCode.Conflict, "limit_reached")));
        Assert.Equal(("unpublished_images", budget, budget - 1024),
            Details((await client.PostAsync("drafts", ApiItems.Proposal(withImage.DeepClone().AsObject()))).Expect(HttpStatusCode.Conflict, "limit_reached")));
        Assert.Equal(("unpublished_images", budget, budget - 1024), Details((await client.SendAsync(HttpMethod.Patch, $"drafts/{draft}", new
        {
            version = 1,
            items = new[] { ApiItems.Patch(videos[2], new { coverImageId = late[1], imageIds = new[] { late[1] } }) },
        })).Expect(HttpStatusCode.Conflict, "limit_reached")));
        Assert.Equal(("unpublished_images", budget, budget - 1024), Details((await client.PostAsync($"submissions/{pending}/revisions", new
        {
            revision = 1,
            items = new[] { ApiItems.Patch(videos[1], new { coverImageId = late[2], imageIds = new[] { late[2] } }) },
        })).Expect(HttpStatusCode.Conflict, "limit_reached")));
        Assert.Equal(before, await StateAsync());
        Assert.Equal(1, await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT current_revision FROM submissions WHERE id = '{pending}'"));

        // Deleting the large upload returns the capacity, and the same proposal then passes.
        (await client.SendAsync(HttpMethod.Delete, $"images/{seededUse}", null)).Expect(HttpStatusCode.NoContent);
        (await client.PostAsync("proposals", ApiItems.Proposal(withImage))).Expect(HttpStatusCode.Created);
    }

    [Fact]
    [Trait("Case", "M2-02")]
    [Trait("Case", "M2-05")]
    [Trait("Case", "M4-10")]
    public async Task A_full_restriction_and_required_two_factor_enrollment_refuse_every_request_with_the_way_out()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK);

        // A full acknowledgment restriction blocks both APIs, discovery included, without counting the refused requests.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var privacy = await admin.PublishDocumentAsync("privacy_policy", "# Privacy", "full");
        var counted = await M4ContributionFailureTests.UsedAsync(share);
        foreach (var call in new[]
        {
            await client.GetAsync("capabilities"),
            await client.GetAsync("records?type=video&q=Harbor"),
            await client.PostAsync("proposals", Tag()),
        })
        {
            call.Expect(HttpStatusCode.Forbidden, "acknowledgment_required");
            var restriction = call.Json["details"]!["restriction"]!;
            Assert.Equal(("no_api_access", "/help/acknowledgments"), (restriction.Str("effect"), restriction.Str("webPath")));
            Assert.False(string.IsNullOrWhiteSpace(restriction.Str("resolution")));
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await client.Http.GetAsync("v1/capabilities", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(counted, await M4ContributionFailureTests.UsedAsync(share));
        await carla.AcknowledgeAsync("privacy_policy", privacy.Revision);
        (await client.PostAsync("proposals", Tag())).Expect(HttpStatusCode.Created);

        // Required 2FA: the same key is refused until its owner enrolls in the web app, then works again.
        await admin.SetSettingAsync("security.two_factor_policy", "all_accounts");
        var enroll = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.Forbidden, "two_factor_enrollment_required");
        Assert.Equal("no_api_access", enroll.Json["details"]!["restriction"]!.Str("effect"));
        (await client.PostAsync("proposals", Tag())).Expect(HttpStatusCode.Forbidden, "two_factor_enrollment_required");
        await carla.EnrollTwoFactorAsync(share);
        (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        await admin.EnrollTwoFactorAsync(share);
    }

    [Fact]
    [Trait("Case", "M2-08")]
    public async Task An_overlapping_draft_is_named_to_its_author_and_replaced_only_on_request()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dawn" })))["v"];
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);

        // The member started an edit of the video in the web app.
        var web = await carla.CreateDraftAsync(M2Scenario.Edit(video, "video", 1, new { title = "Harbor at dawn", description = "Typed in the web app." }));

        // The client's draft for the same video is refused with the existing draft and its records; nothing changes.
        var edit = ApiItems.Proposal(ApiItems.Edit(video, "video", 1, new { publishedOn = "2025-11-02" }));
        var exists = (await client.PostAsync("drafts", edit)).Expect(HttpStatusCode.Conflict, "draft_exists");
        Assert.Equal(web.Id.ToString(), exists.Json["details"]!.Str("draftId"));
        Assert.Equal([video], M4ContributionDiscoveryTests.Strings(exists.Json["details"]!["recordIds"]));
        Assert.Equal("Typed in the web app.", (await client.GetAsync($"drafts/{web.Id}")).Expect(HttpStatusCode.OK).Json["items"]![0]!["changes"]!.Str("description"));

        // Only an explicit replacement discards the web draft, as a whole.
        edit["replaceDraftId"] = web.Id.ToString();
        var replaced = (await client.PostAsync("drafts", edit)).Expect(HttpStatusCode.Created).Json;
        (await client.GetAsync($"drafts/{web.Id}")).Expect(HttpStatusCode.NotFound);
        var listed = Assert.Single((await carla.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);
        Assert.Equal(replaced.Str("id"), listed.Id.ToString());
    }

    private static (int Maximum, int Usage, int Remaining) Usage(JsonNode? node) =>
        (node!["maximum"]!.GetValue<int>(), node["usage"]!.GetValue<int>(), node["remaining"]!.GetValue<int>());

    private static (string Limit, long Maximum, long Usage) Details(ApiCall call) =>
        (call.Json["details"]!.Str("limit"), call.Json["details"]!["maximum"]!.GetValue<long>(), call.Json["details"]!["usage"]!.GetValue<long>());

    private static void AssertLimit(ApiCall call, string limit, long maximum, long usage)
    {
        call.Expect(HttpStatusCode.Conflict, "limit_reached");
        Assert.Equal((limit, maximum, usage), Details(call));
        Assert.Contains(maximum.ToString(System.Globalization.CultureInfo.InvariantCulture), call.Json.Str("message"), StringComparison.Ordinal);
    }
}
