using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// A targeted comment names an item that exists (vision 640; reconciliation, still open row 3): one image of the
/// gallery and one proposed file version are accepted, while a key the targeted field of the revision does not hold,
/// or an item of a single-valued field, is refused before anything is stored, in the web app and the Contribution API.
/// </summary>
public sealed class Round2CommentTargetTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private const string Oshash = "8a3f0c2b9d4e6f17";

    [Fact]
    [Trait("Case", "M5-07")]
    public async Task A_comment_names_a_real_gallery_image_or_file_version_and_an_unknown_item_is_refused()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var maya = await share.AddModeratorAsync(admin, "maya");
        var gallery = new[]
        {
            (await carla.UploadAsync(TestImages.Jpeg(1280, 720))).Id,
            (await carla.UploadAsync(TestImages.Jpeg(1024, 576))).Id,
            (await carla.UploadAsync(TestImages.Png(900, 600))).Id,
        };
        var document = new JsonObject { ["title"] = "Harbor at dawn", ["imageIds"] = new JsonArray([.. gallery.Select(i => (JsonNode)i)]) };
        var draft = await carla.CreateDraftAsync(new
        {
            @ref = "new-1",
            type = "video",
            action = "create",
            document,
            versions = new[] { new { oshash = Oshash, label = "1080p" } },
        });
        var submitted = await carla.PreviewAndSubmitAsync(draft);
        var id = submitted.SubmissionId!.Value;

        // The third gallery image and the proposed file version, by the keys the comparison uses.
        var onImage = await maya.CommentAsync(id, "Is the third image a still from the film?", asReviewer: true,
            target: new { @ref = "new-1", field = "imageIds", item = gallery[2] });
        var onVersion = await maya.CommentAsync(id, "Which encode is this?", asReviewer: true,
            target: new { @ref = "new-1", field = "versions", item = Oshash });
        Assert.Equal(gallery[2], onImage["target"]!["item"]!.GetValue<string>());
        Assert.Equal(Oshash, onVersion["target"]!["item"]!.GetValue<string>());

        // Keys the field does not hold, and any item of a field with one value, are refused.
        foreach (var target in new object[]
        {
            new { @ref = "new-1", field = "imageIds", item = "zzz" },
            new { @ref = "new-1", field = "versions", item = "zzz" },
            new { @ref = "new-1", field = "versions", item = "0000000000000000" },
            new { @ref = "new-1", field = "title", item = "Harbor at dawn" },
            new { @ref = "new-1", field = "coverImageId", item = gallery[0] },
        })
        {
            var refused = await maya.FailPostAsync($"/api/web/review/submissions/{id}/comments", new { body = "?", target }, HttpStatusCode.UnprocessableEntity);
            Assert.Equal(("target.item", "unknown_item"), (refused.Fields![0].Field, refused.Fields[0].Code));
        }

        // The author replies through the Contribution API under the same rule, and reads the items each comment names.
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        (await client.PostAsync($"submissions/{id}/comments", new { body = "?", target = new { @ref = "new-1", field = "imageIds", item = "zzz" } }))
            .Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        (await client.PostAsync($"submissions/{id}/comments", new
        {
            body = "It is.",
            parentId = onImage["id"]!.GetValue<string>(),
            target = new { @ref = "new-1", field = "imageIds", item = gallery[2] }
        })).Expect(HttpStatusCode.Created);
        var read = (await client.GetAsync($"submissions/{id}/comments")).Expect(HttpStatusCode.OK).Json["items"]!.AsArray();
        Assert.Equal(2, read.Count(c => c!["target"]?["item"]?.GetValue<string>() == gallery[2]));
        Assert.Single(read, c => c!["target"]?["item"]?.GetValue<string>() == Oshash);
        Assert.Equal(3, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submission_comments WHERE submission_id = '{id}'"));
    }

    [Fact]
    [Trait("Case", "M5-07")]
    public async Task A_comment_on_an_edit_may_name_an_item_the_revision_removes_from_the_published_record()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Ferry crossing", studioIds = new[] { "t" } }),
            M2Scenario.Create("t", "studio", new { name = "North Pier" }),
            M2Scenario.Create("u", "studio", new { name = "South Quay" }));
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["v"], "video", 1, new { title = "Ferry crossing", studioIds = new[] { ids["u"] } }));

        // The removed studio still shows in the comparison, so a comment can point at it; a record never linked cannot.
        await maya.CommentAsync(id, "Why drop North Pier?", asReviewer: true, target: new { @ref = ids["v"], field = "studioIds", item = ids["t"] });
        await maya.CommentAsync(id, "South Quay is right.", asReviewer: true, target: new { @ref = ids["v"], field = "studioIds", item = ids["u"] });
        var refused = await maya.FailPostAsync($"/api/web/review/submissions/{id}/comments",
            new { body = "?", target = new { @ref = ids["v"], field = "studioIds", item = ids["v"] } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(("target.item", "unknown_item"), (refused.Fields![0].Field, refused.Fields[0].Code));
    }
}
