using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Every Contribution API operation against a running share, with each response checked against the contract (M4-01:
/// the examples' shapes hold for real responses): record search and reads, drafts, images in object storage, comments,
/// withdrawal and copying to a draft, file versions, matches with per-detail consent, own reports, and archival and
/// reactivation requests as proposal items. Includes M4-10's large upload (413).
/// </summary>
public sealed class M4ContributionOperationsTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M4-01")]
    [Trait("Case", "M4-10")]
    public async Task Every_operation_answers_in_the_shape_of_the_contract()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute", "manage_submissions")).Secret);
        foreach (var name in new[] { "Northwind Pictures", "Northwind Films", "Northwind Studio" })
        {
            await admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name }));
        }
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dawn" })))["v"];
        var spare = (await admin.PublishDirectlyAsync(M2Scenario.Create("w", "video", new { title = "Pier at dusk" })))["w"];
        var version = await admin.AddVersionAsync(video, HashScenario.Hash(301));

        // Record search pages with a cursor; a record read carries the revision, lock, own draft, and versions.
        var first = (await client.GetAsync("records?type=studio&q=Northwind&limit=2")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(2, first["items"]!.AsArray().Count);
        var rest = (await client.GetAsync($"records?type=studio&q=Northwind&limit=2&cursor={first.Str("next")}")).Expect(HttpStatusCode.OK).Json;
        Assert.Single(rest["items"]!.AsArray());
        Assert.Null(rest["next"]);
        (await client.GetAsync("records?type=films&q=x")).Expect(HttpStatusCode.BadRequest);
        var record = (await client.GetAsync($"records/{video}")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(1, record["revision"]!.GetValue<int>());
        Assert.False(record["lock"]!["locked"]!.GetValue<bool>());
        Assert.Null(record["yourDraftId"]);
        Assert.Equal(version, Assert.Single(record["versions"]!.AsArray())!.Str("id"));
        (await client.GetAsync("records/nosuchrecord0001")).Expect(HttpStatusCode.NotFound);

        // Images live in object storage: upload, read, thumbnail, delete. Oversized and unsupported files are refused.
        var upload = (await client.UploadAsync(TestImages.Jpeg(1200, 800))).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("image/webp", upload.Str("mediaType"));
        Assert.True(upload["budget"]!["usage"]!.GetValue<long>() > 0);
        var image = (await client.GetAsync($"images/{upload.Str("id")}")).Expect(HttpStatusCode.OK);
        Assert.Equal("image/webp", image.MediaType);
        (await client.GetAsync($"images/{upload.Str("id")}/thumbnail")).Expect(HttpStatusCode.OK);
        var oversized = (await client.UploadAsync(new byte[21 * 1024 * 1024])).Expect(HttpStatusCode.RequestEntityTooLarge, "image_too_large");
        // The same unit as the web app (decision record 0017): "20 MB".
        Assert.Contains("at most 20 MB.", oversized.Text, StringComparison.Ordinal);
        (await client.UploadAsync("not an image"u8.ToArray(), mediaType: "text/plain")).Expect(HttpStatusCode.UnprocessableEntity);
        var kept = (await client.UploadAsync(TestImages.Jpeg(800, 600))).Expect(HttpStatusCode.Created).Json;
        (await client.SendAsync(HttpMethod.Delete, $"images/{upload.Str("id")}", null)).Expect(HttpStatusCode.NoContent);
        (await client.GetAsync($"images/{upload.Str("id")}")).Expect(HttpStatusCode.NotFound);

        // Drafts: create, list, read, update with a new item and a removal, preview, submit, delete.
        var draft = (await client.PostAsync("drafts", ApiItems.Proposal(
            ApiItems.Edit(video, "video", 1, new { description = "A night walk.", coverImageId = kept.Str("id"), imageIds = new[] { kept.Str("id") } }),
            ApiItems.Create("tmp", "studio", new { name = "Temporary" })))).Expect(HttpStatusCode.Created).Json;
        var draftId = draft.Str("id");
        Assert.Equal(draftId, (await client.GetAsync("drafts")).Expect(HttpStatusCode.OK).Json["items"]![0]!.Str("id"));
        Assert.Equal(draftId, (await client.GetAsync($"records/{video}")).Json.Str("yourDraftId"));
        var updated = (await client.SendAsync(HttpMethod.Patch, $"drafts/{draftId}", new
        {
            version = 1,
            items = new[] { ApiItems.Patch(video, new { publishedOn = "2025-11-02" }) },
            removeItems = new[] { "tmp" },
        })).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(2, updated["version"]!.GetValue<int>());
        var edit = Assert.Single(updated["items"]!.AsArray())!;
        Assert.Equal("A night walk.", edit["changes"]!.Str("description"));
        Assert.Equal("2025-11-02", edit["changes"]!.Str("publishedOn"));
        Assert.Null(edit["changes"]!["title"]);
        (await client.GetAsync($"drafts/{draftId}")).Expect(HttpStatusCode.OK);
        var preview = (await client.PostAsync($"drafts/{draftId}/validate", new { version = 2 }, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.True(preview["valid"]!.GetValue<bool>(), preview.ToJsonString());
        var submitted = (await client.PostAsync($"drafts/{draftId}/submit", new { version = 2, previewToken = preview.Str("previewToken") }))
            .Expect(HttpStatusCode.Created).SubmissionId();
        var locked = (await client.GetAsync($"records/{video}")).Json["lock"]!;
        Assert.True(locked["yours"]!.GetValue<bool>());
        Assert.Equal(submitted.ToString(), locked.Str("submissionId"));
        var discarded = (await client.PostAsync("drafts", ApiItems.Proposal(ApiItems.Create("x", "studio", new { name = "Discarded" })))).Expect(HttpStatusCode.Created).Json;
        (await client.SendAsync(HttpMethod.Delete, $"drafts/{discarded.Str("id")}?version=1", null)).Expect(HttpStatusCode.NoContent);
        (await client.GetAsync($"drafts/{discarded.Str("id")}")).Expect(HttpStatusCode.NotFound);

        // Comments, withdrawal, and copying the withdrawn submission into a new draft.
        var comment = (await client.PostAsync($"submissions/{submitted}/comments", new { body = "The date comes from the label." })).Expect(HttpStatusCode.Created).Json;
        Assert.True(comment["byYou"]!.GetValue<bool>());
        Assert.Single((await client.GetAsync($"submissions/{submitted}/comments")).Expect(HttpStatusCode.OK).Json["items"]!.AsArray());
        var withdrawn = (await client.PostAsync($"submissions/{submitted}/withdraw", new { revision = 1 })).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("withdrawn", withdrawn.Str("status"));
        var copy = (await client.PostAsync($"submissions/{submitted}/copy-to-draft", null)).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("A night walk.", copy["items"]![0]!["changes"]!.Str("description"));

        // File versions: a new hash is added; the same hash again exists and points to a confirmation.
        var added = (await client.PostAsync($"videos/{spare}/versions", new { oshash = HashScenario.Hash(302), label = "720p", width = 1280, height = 720 }))
            .Expect(HttpStatusCode.Created).Json;
        Assert.Equal("added", added.Str("outcome"));
        Assert.True(added["version"]!["suppliedByYou"]?.GetValue<bool>() ?? true);
        var exists = (await client.PostAsync($"videos/{video}/versions", new { oshash = HashScenario.Hash(301) })).Expect(HttpStatusCode.OK).Json;
        Assert.Equal(("exists", "confirm_match"), (exists.Str("outcome"), exists.Str("nextStep")));

        // Confirming shares only the details the member agreed to; sending a value without consent is refused.
        (await client.PostAsync($"videos/{video}/versions/{version}/confirmations", new
        {
            consent = new { fileSize = false, resolution = false, durationSeconds = true },
            fileSize = 734_003_200,
            durationSeconds = 1834.5,
        })).Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        var confirmed = (await client.PostAsync($"videos/{video}/versions/{version}/confirmations", new
        {
            consent = new { fileSize = false, resolution = false, durationSeconds = true },
            durationSeconds = 1834.5,
        })).Expect(HttpStatusCode.Created).Json;
        Assert.Equal(("confirmed", "durationSeconds"), (confirmed.Str("outcome"), Assert.Single(confirmed["filledFields"]!.AsArray())!.GetValue<string>()));
        Assert.Null(confirmed["version"]!["fileSize"]);
        Assert.Equal(1834.5, confirmed["version"]!["durationSeconds"]!.GetValue<double>());
        var again = (await client.PostAsync($"videos/{video}/versions/{version}/confirmations", new { consent = new { fileSize = false, resolution = false, durationSeconds = false } }))
            .Expect(HttpStatusCode.OK).Json;
        Assert.Equal("already_confirmed", again.Str("outcome"));
        (await client.PostAsync($"videos/{video}/versions/v-unknown01/confirmations", new { consent = new { fileSize = false, resolution = false, durationSeconds = false } }))
            .Expect(HttpStatusCode.NotFound, "version_not_found");

        // Reports: created, updated, listed, and read; they never name other reporters.
        var report = (await client.PostAsync($"videos/{video}/versions/{version}/reports", new { explanation = "The file is the trailer.", suggestedVideoId = spare }))
            .Expect(HttpStatusCode.Created).Json;
        Assert.Equal("created", report.Str("outcome"));
        (await client.PostAsync($"videos/{video}/versions/{version}/reports", new { explanation = "The file is the trailer, not the feature." })).Expect(HttpStatusCode.OK);
        Assert.Single((await client.GetAsync("match-reports")).Expect(HttpStatusCode.OK).Json["items"]!.AsArray());
        Assert.Equal("The file is the trailer, not the feature.", (await client.GetAsync($"match-reports/{report.Str("id")}")).Expect(HttpStatusCode.OK).Json.Str("explanation"));

        // Archival and reactivation requests are proposal items, always decided by a reviewer.
        var archival = (await client.PostAsync("proposals", ApiItems.Proposal(new JsonObject
        {
            ["ref"] = spare,
            ["type"] = "video",
            ["action"] = "archive",
            ["explanation"] = "A duplicate of Harbor at dawn.",
        }))).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("manual_decision", archival["review"]!.Str("route"));
        var archivalState = (await client.GetAsync($"records/{spare}")).Json["archivalRequest"]!;
        Assert.True(archivalState["open"]!.GetValue<bool>() && archivalState["yours"]!.GetValue<bool>());
        (await client.PostAsync($"submissions/{archival.Str("submissionId")}/withdraw", new { revision = 1 })).Expect(HttpStatusCode.OK);
        var studio = (await admin.PublishDirectlyAsync(M2Scenario.Create("o", "studio", new { name = "Old Harbor Films" })))["o"];
        await mona.ArchiveAsync(studio, "Duplicate of Northwind Pictures.");
        var archived = (await client.GetAsync($"archived-records/{studio}")).Expect(HttpStatusCode.OK).Json;
        Assert.True(archived["reactivationAvailable"]!.GetValue<bool>());
        var reactivation = (await client.PostAsync("proposals", ApiItems.Proposal(new JsonObject
        {
            ["ref"] = studio,
            ["type"] = "studio",
            ["action"] = "reactivate",
            ["baseRevision"] = archived["revision"]!.GetValue<int>(),
            ["changes"] = new JsonObject { ["name"] = "Old Harbor Films Ltd." },
            ["explanation"] = "The studio still releases films.",
        }))).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("submitted", reactivation.Str("outcome"));
        Assert.False((await client.GetAsync($"archived-records/{studio}")).Json["reactivationAvailable"]!.GetValue<bool>());

        // A reviewer's approval in the web app applies both requests: the studio returns under its corrected name, and a
        // second archival request archives the video.
        await mona.ApproveAsync(Guid.Parse(reactivation.Str("submissionId")), 1);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, studio));
        Assert.Equal("Old Harbor Films Ltd.", (await client.GetAsync($"records/{studio}")).Expect(HttpStatusCode.OK).Json["document"]!.Str("name"));
        var second = (await client.PostAsync("proposals", ApiItems.Proposal(new JsonObject
        {
            ["ref"] = spare,
            ["type"] = "video",
            ["action"] = "archive",
            ["explanation"] = "A duplicate of Harbor at dawn.",
        }))).Expect(HttpStatusCode.Created).SubmissionId();
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, spare));
        await mona.ApproveAsync(second, 1);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, spare));
        (await client.GetAsync($"archived-records/{spare}")).Expect(HttpStatusCode.OK);
    }
}
