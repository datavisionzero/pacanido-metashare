using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// "If combining changes would exceed the 20-image limit, the author chooses which images to keep" (vision: drafts and
/// intervening catalog changes). A resumed web draft and a Contribution API edit from an older revision meet the same
/// <c>limit</c> conflict and resolve it the same way.
/// </summary>
public sealed class ClosureGalleryLimitMergeTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private static string[] Ids(JsonNode? node) => [.. node!.AsArray().Select(n => n!.GetValue<string>())];

    /// <summary>A video with ten of the Administrator's images, then a second revision that adds five more.</summary>
    private static async Task<(string Video, string[] Published, string[] Added)> GrowingVideoAsync(MemberClient admin)
    {
        var published = new List<string>();
        for (var i = 0; i < 10; i++)
        {
            published.Add((await admin.UploadAsync(TestImages.Png(300 + i, 200))).Id);
        }
        var video = (await admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("Harbor at dawn", "v", [.. published])))["v"];
        return (video, [.. published], []);
    }

    private static async Task<string[]> AddFiveAsync(MemberClient admin, string video, string[] published)
    {
        var added = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            added.Add((await admin.UploadAsync(TestImages.Png(500 + i, 300))).Id);
        }
        var current = await admin.RecordAsync(video);
        current["imageIds"] = new JsonArray([.. published.Concat(added).Select(id => (JsonNode)id)]);
        await admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, current));
        return [.. added];
    }

    private static async Task<string[]> UploadSixAsync(MemberClient member)
    {
        var mine = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            mine.Add((await member.UploadAsync(TestImages.Jpeg(640 + i, 360))).Id);
        }
        return [.. mine];
    }

    [Fact]
    [Trait("Case", "M2-09")]
    public async Task A_resumed_draft_over_20_images_asks_which_images_to_keep()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var (video, published, _) = await GrowingVideoAsync(admin);
        var mine = await UploadSixAsync(carla);
        var draft = await carla.CreateDraftAsync(M2Scenario.Edit(video, "video", 1,
            new { title = "Harbor at dawn", imageIds = published.Concat(mine).ToArray(), coverImageId = published[0] }));
        var added = await AddFiveAsync(admin, video, published);

        // Resuming shows the limit conflict with the combined gallery and the published one.
        var resumed = await carla.JsonAsync($"/api/web/contributions/drafts/{draft.Id}");
        var conflict = Assert.Single(Assert.Single(resumed["catalogChanges"]!.AsArray())!["conflicts"]!.AsArray())!;
        Assert.Equal(("imageIds", "limit", "limit"), (conflict["field"]!.GetValue<string>(), conflict["item"]!.GetValue<string>(), conflict["kind"]!.GetValue<string>()));
        Assert.Equal(21, Ids(conflict["draft"]).Length);
        Assert.Equal(published.Concat(added), Ids(conflict["current"]));
        var blocked = await carla.PreviewAsync(draft);
        Assert.Contains(blocked.Errors, e => (e.Ref, e.Field, e.Code) == (video, "imageIds", "merge_conflict"));

        // A choice of 21 is refused; leaving out one catalog addition keeps twenty.
        var tooMany = await carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/resolve", new
        {
            version = draft.Version,
            resolutions = new[] { new { @ref = video, field = "imageIds", item = "limit", choice = "correction", value = Ids(conflict["draft"]) } },
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Contains(tooMany.Fields!, f => (f.Field, f.Code) == ("resolutions", "invalid_selection"));
        var keep = Ids(conflict["draft"]).Where(id => id != added[4]).ToArray();
        var rebased = await carla.PostAsync<DraftDto>($"/api/web/contributions/drafts/{draft.Id}/resolve", new
        {
            version = draft.Version,
            resolutions = new[] { new { @ref = video, field = "imageIds", item = "limit", choice = "correction", value = keep } },
        });
        Assert.Equal(keep, Ids(Assert.Single(rebased.Items).Document["imageIds"]));

        var submitted = await carla.PreviewAndSubmitAsync(rebased);
        await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        var record = await carla.RecordAsync(video);
        Assert.Equal(20, Ids(record["imageIds"]).Length);
        Assert.DoesNotContain(added[4], Ids(record["imageIds"]));
        Assert.Equal(published[0], record["coverImageId"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M4-04")]
    public async Task A_contribution_api_edit_over_20_combined_images_resolves_with_the_images_to_keep()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var (video, published, _) = await GrowingVideoAsync(admin);
        var mine = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            mine.Add((await client.UploadAsync(TestImages.Jpeg(640 + i, 360))).Expect(HttpStatusCode.Created).Json["id"]!.GetValue<string>());
        }
        var added = await AddFiveAsync(admin, video, published);

        var edit = ApiItems.Proposal(ApiItems.Edit(video, "video", 1, new { imageIds = published.Concat(mine).ToArray() }));
        var refused = (await client.PostAsync("proposals", edit)).Expect(HttpStatusCode.Conflict, "merge_conflicts");
        var conflict = Assert.Single(refused.Json["details"]!["conflicts"]!.AsArray())!;
        Assert.Equal(("imageIds", "limit", "limit"), (conflict["field"]!.GetValue<string>(), conflict["item"]!.GetValue<string>(), conflict["kind"]!.GetValue<string>()));
        Assert.Equal(21, Ids(conflict["proposed"]).Length);
        Assert.Equal(published.Concat(added), Ids(conflict["current"]));

        // An image from neither side is refused; keeping the published gallery plus five of Carla's images works.
        edit["resolutions"] = new JsonArray(new JsonObject
        {
            ["ref"] = video,
            ["field"] = "imageIds",
            ["item"] = "limit",
            ["choice"] = "correction",
            ["value"] = new JsonArray([.. published.Append("A" + new string('b', 21)).Select(id => (JsonNode)id)]),
        });
        var invalid = (await client.PostAsync("proposals", edit)).Expect(HttpStatusCode.UnprocessableEntity);
        Assert.Contains("invalid_selection", invalid.Text, StringComparison.Ordinal);
        var keep = published.Concat(added).Concat(mine.Take(5)).ToArray();
        edit["resolutions"] = new JsonArray(new JsonObject
        {
            ["ref"] = video,
            ["field"] = "imageIds",
            ["item"] = "limit",
            ["choice"] = "correction",
            ["value"] = new JsonArray([.. keep.Select(id => (JsonNode)id)]),
        });
        var id = (await client.PostAsync("proposals", edit)).Expect(HttpStatusCode.Created).SubmissionId();
        await admin.ApproveAsync(id, 1);
        var record = await carla.RecordAsync(video);
        Assert.Equal(20, Ids(record["imageIds"]).Length);
        Assert.Equal(published.Concat(added), Ids(record["imageIds"]).Take(15));
    }
}
