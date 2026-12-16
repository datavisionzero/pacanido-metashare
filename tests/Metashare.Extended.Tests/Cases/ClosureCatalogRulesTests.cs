using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Catalog rules the vision states that no earlier test asserted: optional technical details of file versions, the
/// version limit on reactivation, archived matches in the duplicate check, confidence under pending reports, a
/// private draft that claims nothing, and the text limits of the vision's limits table.
/// </summary>
public sealed class ClosureCatalogRulesTests(PostgresFixture postgres)
{
    /// <summary>A character outside the Basic Multilingual Plane: one character, two UTF-16 code units.</summary>
    private const string Wide = "\U0001F39E";

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    [Fact]
    [Trait("Case", "M3-02")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Administrators_cannot_make_file_size_resolution_or_duration_mandatory()
    {
        // Vision: "File size, resolution, and duration are always optional ... Administrators cannot make these details
        // mandatory." and "Administrators can require additional video metadata while file versions remain optional."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        string[] details = ["fileSize", "width", "height", "durationSeconds", "resolution", "versions"];
        var refused = await world.Admin.FailAsync(HttpMethod.Put, ProfileScenario.RequirementsPath,
            new { requirements = new { video = details } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(details.Select((_, i) => ($"requirements.video[{i}]", "unknown_field")), refused.Fields!.Select(f => (f.Field, f.Code)));
        Assert.Empty((await world.Admin.GetAsync<JsonObject>(ProfileScenario.RequirementsPath))["requirements"]!.AsObject());

        // With a real video requirement in force, a video without versions and a version with only its OSHash pass.
        var studio = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Quarry Lane" })))["s"];
        await world.Admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds") });
        var withoutVersions = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(
            M2Scenario.Create("v", "video", new { title = "Granite steps", studioIds = new[] { studio } })));
        Assert.Empty(withoutVersions.Errors);
        var bareHash = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(
            M2Scenario.Create("v", "video", new { title = "Granite stairs", studioIds = new[] { studio } }, versions: new[] { new { oshash = HashScenario.Hash(1) } })));
        Assert.Empty(bareHash.Errors);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Slate roof", studioIds = new[] { studio } })))["v"];
        await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(2));
    }

    [Fact]
    [Trait("Case", "M3-05")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_reactivation_that_would_exceed_one_hundred_versions_is_refused_on_every_path()
    {
        // Vision: "Check the resulting count for additions, reactivations, reassignments, and merges ... If the result
        // would exceed 100, identify the affected video and leave the operation unapplied."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Tide tables" })))["v"];
        for (var i = 0; i < 99; i++)
        {
            await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(i));
        }
        await world.Admin.ArchiveAsync(videoId, "Archived while the cuts are checked.");
        var revision = (await world.Carla.GetAsync<JsonObject>($"/api/web/archived-records/{videoId}"))["revision"]!.GetValue<int>();

        // A contributor's reactivation request with two new versions names the video and cannot be submitted.
        var oversized = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(ArchiveScenario.Reactivate(videoId, "video", revision,
            versions: new[] { new { oshash = HashScenario.Hash(100) }, new { oshash = HashScenario.Hash(101) } })));
        var limit = Assert.Single(oversized.Errors, e => e.Code == "version_limit_reached");
        Assert.Equal((videoId, "versions"), (limit.Ref, limit.Field));
        Assert.Equal($"Tide tables ({videoId}) would have 101 file versions. A video can have at most 100, so nothing was changed.", limit.Message);
        Assert.Null(oversized.PreviewToken);

        // The moderator's direct reactivation is refused the same way, names the video, and leaves it archived and unchanged.
        var direct = await MemberClient.ReadError(await world.Admin.TryReactivateAsync(videoId, versions: new[] { new { oshash = HashScenario.Hash(100) }, new { oshash = HashScenario.Hash(101) } }),
            HttpStatusCode.UnprocessableEntity);
        var field = Assert.Single(direct.Fields!, f => f.Code == "version_limit_reached");
        Assert.Equal($"{videoId}.versions", field.Field);
        Assert.Contains($"Tide tables ({videoId}) would have 101 file versions", field.Message, StringComparison.Ordinal);
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE hash IN ('{HashScenario.Hash(100)}', '{HashScenario.Hash(101)}')"));

        // Exactly one new version fits: another contributor's request passes review (Carla still holds her draft), and
        // its approval brings the video back with 100 versions.
        var request = await world.Cleo.SubmitForReviewAsync(ArchiveScenario.Reactivate(videoId, "video", revision,
            versions: new[] { new { oshash = HashScenario.Hash(100) } }));
        await world.Admin.ApproveAsync(request, 1);
        Assert.Equal("approved", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{request}'"));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
        Assert.Equal(100, (await world.Reader.VisibleVersionsAsync(videoId))!.Count);

        // At 100 versions the next addition is refused and names the video.
        var full = await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/records/{videoId}/versions", new { oshash = HashScenario.Hash(102) }, HttpStatusCode.Conflict);
        Assert.Equal("version_limit_reached", full.Code);
        Assert.Equal(videoId, full.Details!["videoId"].GetString());
    }

    [Fact]
    [Trait("Case", "M3-10")]
    [Trait("Closure", "untested-behaviours")]
    public async Task The_duplicate_check_marks_archived_matches_with_the_reactivation_step_and_the_oshash_requirement()
    {
        // Vision: "When a proposed record matches an archived record of the same type, the web app and Contribution API
        // identify it as archived. For videos, both also indicate whether reactivation requires an OSHash."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("m", "video", new { title = "Lighthouse keeper" }),
            M2Scenario.Create("l", "video", new { title = "Ferry crossing" }),
            M2Scenario.Create("p", "person", new { name = "Ines Moreau" }));
        var lastVersion = await world.Carla.AddVersionAsync(ids["l"], HashScenario.Hash(7));
        await world.Admin.ArchiveAsync(ids["m"], "Archived on request of the studio.");
        await world.Admin.RemoveVersionDirectlyAsync(ids["l"], lastVersion, expectArchival: true);
        await world.Admin.ArchiveAsync(ids["p"], "Archived while the credits are checked.");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["l"]));

        var expected = new Dictionary<string, (string Id, bool? RequiresOshash)>
        {
            ["Lighthouse keeper"] = (ids["m"], false),
            ["Ferry crossing"] = (ids["l"], true),
            ["Ines Moreau"] = (ids["p"], null),
        };

        // The web app's preview.
        foreach (var (name, (id, requiresOshash)) in expected)
        {
            var type = name == "Ines Moreau" ? "person" : "video";
            object document = type == "person" ? new { name } : new { title = name };
            var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("n", type, document));
            var preview = await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
            AssertArchivedMatch(preview, id, requiresOshash);
            await MemberClient.Expect(await world.Carla.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{draft.Id}"), HttpStatusCode.NoContent);
        }

        // The Contribution API's preview.
        using var client = new ContributionClient(share, (await world.Carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        foreach (var (name, (id, requiresOshash)) in expected)
        {
            var type = name == "Ines Moreau" ? "person" : "video";
            object document = type == "person" ? new { name } : new { title = name };
            var preview = (await client.PostAsync("proposals/preview", ApiItems.Proposal(ApiItems.Create("n", type, document)), operationKey: null)).Expect(HttpStatusCode.OK).Json;
            AssertArchivedMatch(preview, id, requiresOshash);
        }

        static void AssertArchivedMatch(JsonObject preview, string id, bool? requiresOshash)
        {
            var flag = Assert.Single(preview["duplicates"]!.AsArray())!;
            Assert.True(flag["explanationRequired"]!.GetValue<bool>());
            var match = Assert.Single(flag["matches"]!.AsArray())!;
            Assert.Equal(("archived_record", id, "request_reactivation"),
                (match["kind"]!.GetValue<string>(), match["recordId"]!.GetValue<string>(), match["nextStep"]!.GetValue<string>()));
            Assert.Equal(requiresOshash, match["requiresOshash"]?.GetValue<bool>());
        }
    }

    [Fact]
    [Trait("Case", "M3-06")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Pending_reports_never_change_confidence_and_confirmations_never_resolve_a_report()
    {
        // Vision: "Pending reports have no effect on availability or confidence, regardless of their number. Only a
        // Moderator or Administrator can resolve the reports." and confirmations "do not ... resolve a conflict automatically."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var dana = await share.AddMemberAsync(world.Admin, "contributor", "dana");
        var erin = await share.AddMemberAsync(world.Admin, "contributor", "erin");
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Clockwork birds" })))["v"];
        var hash = HashScenario.Hash(40);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, hash));

        // Three reports from three accounts leave the probable match available and probable.
        var reports = new List<Guid>
        {
            await world.Cleo.ReportAsync(videoId, versionId, "The file is a different cut."),
            await world.Reader.ReportAsync(videoId, versionId, "The file shows another film."),
            await maya.ReportAsync(videoId, versionId, "The runtime does not match."),
        };
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, hash));

        // A confirmation reaches the threshold: the match becomes exact despite the reports, and the reports stay open.
        await dana.ConfirmAsync(videoId, versionId);
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, hash));
        await erin.ConfirmAsync(videoId, versionId);
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, hash));
        foreach (var report in reports)
        {
            Assert.Equal("open", await HashScenario.ReportStatusAsync(share, report));
        }
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        var entry = Assert.Single((await maya.GetAsync<JsonObject>("/api/web/review/match-reports"))["items"]!.AsArray())!;
        Assert.Equal((association, 3), (entry["associationId"]!.GetValue<long>(), entry["openReports"]!.GetValue<int>()));

        // A further report after the match became exact does not lower it either.
        await erin.ReportAsync(videoId, versionId, "On second thought, the audio track differs.");
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(api, hash));
        Assert.Equal(2L, await HashScenario.CountedConfirmationsAsync(share, association));
        Assert.Empty(await world.Cleo.NoticesAsync("hash_report_decided"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    [Trait("Closure", "untested-behaviours")]
    public async Task A_private_draft_claims_no_external_id()
    {
        // Vision: "An accepted submission reserves its proposed IDs together with its record locks ... A private draft
        // reserves nothing."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var carlasDraft = await world.Carla.CreateDraftAsync(M2Scenario.Create("p", "person", new { name = "Ada Lovelace", externalId1 = "nm0042" }));
        Assert.Empty((await world.Carla.PreviewAsync(carlasDraft)).Errors);
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, "external_id = 'nm0042'"));

        // Cleo is not told about Carla's draft and can submit the same ID.
        var cleos = await world.Cleo.CreateDraftAsync(M2Scenario.Create("p", "person", new { name = "Augusta King", externalId1 = "nm0042" }));
        Assert.Empty((await world.Cleo.PreviewAsync(cleos)).Errors);
        var submitted = await world.Cleo.PreviewAndSubmitAsync(cleos);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"external_id = 'nm0042' AND submission_id = '{submitted.SubmissionId}'"));

        // Only now does Carla's draft meet a claim, as another member's pending proposal.
        var issue = Assert.Single((await world.Carla.PreviewAsync(carlasDraft)).Errors);
        Assert.Equal(("external_id_pending", "externalId1"), (issue.Code, issue.Field));
    }

    [Fact]
    [Trait("Case", "M2-17")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Reasons_comments_explanations_and_report_texts_allow_2000_characters_and_never_more()
    {
        // Vision limits table: "Reasons, comments, duplicate explanations, and report texts | 2,000 characters". A
        // character is what a member sees, so 2,000 characters outside the Basic Multilingual Plane fit as well.
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Copper mine" }),
            M2Scenario.Create("b", "video", new { title = "Salt flats" }),
            M2Scenario.Create("c", "video", new { title = "Wind farm" }),
            M2Scenario.Create("p", "person", new { name = "Odile Marchand" }));
        var versionId = await world.Carla.AddVersionAsync(ids["a"], HashScenario.Hash(60));
        var fits = Repeat(Wide, 2000);
        var tooLong = Repeat("a", 2001);

        // Comments in a review thread, from the reviewer and from the author, and the approval comment.
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Glass works" }));
        var comment = await world.Admin.CommentAsync(id, fits, asReviewer: true);
        Assert.Equal(fits, comment["body"]!.GetValue<string>());
        AssertLength(await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/comments", new { body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
        AssertLength(await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/submissions/{id}/comments", new { body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
        AssertLength(await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/request-changes", new { revision = 1, reason = tooLong }, HttpStatusCode.UnprocessableEntity), "reason");
        AssertLength(await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{id}/approve", new { revision = 1, comment = tooLong }, HttpStatusCode.UnprocessableEntity), "comment");
        await world.Admin.ApproveAsync(id, 1, fits);

        // A duplicate explanation.
        var longExplanation = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(
            M2Scenario.Create("d", "person", new { name = "Odile Marchand" }, explanation: tooLong)));
        Assert.Contains(longExplanation.Errors, e => (e.Code, e.Field) == ("length", "explanation"));
        var explained = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("d", "person", new { name = "Odile Marchand" }, explanation: fits));
        var review = await world.Admin.ReviewAsync(explained);
        Assert.Equal(fits, review["duplicates"]![0]!["explanation"]!.GetValue<string>());

        // An archival request, a content report, and a match report.
        Assert.Contains("length", (await ArchiveScenario.ExpectAsync(world.Carla.TryRequestArchivalAsync(ids["b"], tooLong), HttpStatusCode.UnprocessableEntity)).Fields!.Select(f => f.Code));
        await world.Carla.RequestArchivalAsync(ids["b"], fits);
        using (var report = await world.Cleo.TryReportAsync(new { kind = "record", recordId = ids["c"], explanation = tooLong }))
        {
            AssertLength(await MemberClient.ReadError(report, HttpStatusCode.UnprocessableEntity), "explanation");
        }
        var contentReport = await world.Cleo.ReportRecordAsync(ids["c"], fits);
        using (var matchReport = await world.Cleo.TryReportAsync(ids["a"], versionId, tooLong))
        {
            AssertLength(await MemberClient.ReadError(matchReport, HttpStatusCode.UnprocessableEntity), "explanation");
        }
        await world.Cleo.ReportAsync(ids["a"], versionId, fits);

        // Moderation reasons: a direct archival, a content decision, and a match decision.
        AssertLength(await ArchiveScenario.ExpectAsync(maya.TryArchiveAsync(ids["c"], tooLong), HttpStatusCode.UnprocessableEntity), "reason");
        using (var decision = await maya.TryDecideAsync(contentReport["subjectKey"]!.GetValue<string>(), "dismiss", tooLong))
        {
            AssertLength(await MemberClient.ReadError(decision, HttpStatusCode.UnprocessableEntity), "reason");
        }
        await maya.DecideAsync(contentReport["subjectKey"]!.GetValue<string>(), "dismiss", fits);
        var association = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(60));
        using (var hashDecision = await maya.TryDecideAsync(association, new { decision = "dismiss", reason = tooLong }))
        {
            AssertLength(await MemberClient.ReadError(hashDecision, HttpStatusCode.UnprocessableEntity), "reason");
        }
        await maya.DecideAsync(association, new { decision = "dismiss", reason = fits });
    }

    [Fact]
    [Trait("Case", "M5-08")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Announcements_and_administrative_messages_allow_5000_characters_and_never_more()
    {
        // Vision limits table: "Announcements and administrative messages | 5,000 characters".
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var fits = Repeat(Wide, 5000);
        var tooLong = Repeat("a", 5001);

        AssertLength(await world.Admin.FailAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = "Maintenance", body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
        using (var created = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/announcements", new { title = "Maintenance", body = fits }))
        {
            var announcement = await M2Scenario.ReadCreatedAsync<JsonObject>(created);
            Assert.Equal(fits, announcement["body"]!.GetValue<string>());
            AssertLength(await world.Admin.FailAsync(HttpMethod.Put, $"/api/web/admin/announcements/{announcement["id"]!.GetValue<string>()}",
                new { title = "Maintenance", body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
        }

        AssertLength(await world.Admin.FailAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "carla", subject = "Sources", body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
        using var started = await world.Admin.SendAsync(HttpMethod.Post, "/api/web/admin/messages", new { username = "carla", subject = "Sources", body = fits });
        var conversation = await M2Scenario.ReadCreatedAsync<JsonObject>(started);
        var id = conversation["id"]!.GetValue<string>();
        Assert.Equal(fits, (await world.Carla.GetAsync<JsonObject>($"/api/web/messages/{id}"))["messages"]![0]!["body"]!.GetValue<string>());
        AssertLength(await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/messages/{id}/messages", new { body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
        await world.Carla.PostAsync<JsonObject>($"/api/web/messages/{id}/messages", new { body = fits });
        AssertLength(await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/admin/messages/{id}/messages", new { body = tooLong }, HttpStatusCode.UnprocessableEntity), "body");
    }

    [Fact]
    [Trait("Case", "M5-02")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Saved_search_names_allow_100_characters_and_a_member_keeps_at_most_100_searches()
    {
        // Vision limits table: "Names of API keys and saved searches | 100 characters".
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var name = Repeat(Wide, 100);
        var saved = await world.Reader.PostAsync<JsonObject>("/api/web/saved-searches", new { name, collection = "videos", parameters = new Dictionary<string, string>() });
        Assert.Equal(name, saved["name"]!.GetValue<string>());
        var refused = await world.Reader.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = Repeat("a", 101), collection = "videos", parameters = new Dictionary<string, string>() }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name", Assert.Single(refused.Fields!).Field);
        await world.Reader.FailAsync(HttpMethod.Put, $"/api/web/saved-searches/{saved["id"]!.GetValue<string>()}",
            new { name = Repeat("a", 101), collection = "videos", parameters = new Dictionary<string, string>() }, HttpStatusCode.UnprocessableEntity);

        for (var i = 1; i < 100; i++)
        {
            await world.Reader.PostAsync<JsonObject>("/api/web/saved-searches", new { name = $"Search {i:D3}", collection = "videos", parameters = new Dictionary<string, string>() });
        }
        var limit = await world.Reader.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = "One too many", collection = "videos", parameters = new Dictionary<string, string>() }, HttpStatusCode.Conflict);
        Assert.Equal("too_many_saved_searches", limit.Code);
        Assert.Equal(100, (await world.Reader.GetAsync<JsonObject>("/api/web/saved-searches"))["items"]!.AsArray().Count);
        // The limit is per member.
        await world.Carla.PostAsync<JsonObject>("/api/web/saved-searches", new { name = "One too many", collection = "videos", parameters = new Dictionary<string, string>() });
    }

    private static void AssertLength(ErrorDto error, string field) =>
        Assert.Contains(error.Fields!, f => f.Code == "length" && f.Field.EndsWith(field, StringComparison.Ordinal));
}
