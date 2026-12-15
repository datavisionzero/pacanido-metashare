using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-15 across the strands that were built next to the content reports (decision record 0021, "Notes from the M3
/// integration"): claim holders, archived link targets, the archival preview, own match reports, requirement previews,
/// archived corrections, direct reactivation, merges, and version corrections never name a withheld record or show a
/// hidden value to members, and none of these operations lifts a restriction.
/// </summary>
public sealed class M3ContentRestrictionIntegrationTests(PostgresFixture postgres)
{
    private const string HiddenTitle = "Gallowmere slur reel";
    private const string HiddenName = "Briarwick Hale";

    private static string Text(object value) => JsonSerializer.Serialize(value, MemberClient.Json);

    [Fact]
    [Trait("Case", "M3-15")]
    [Trait("Case", "M3-16")]
    public async Task Withheld_records_stay_unnamed_in_every_view_the_integrated_strands_added()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, carla, cleo, rhea) = (world.Admin, world.Carla, world.Cleo, world.Reader);
        var mona = await share.AddModeratorAsync(admin, "mona");
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Harbor Works" }),
            M2Scenario.Create("v", "video", new { title = HiddenTitle, externalId1 = "tt0700100", studioIds = new[] { "s" } }),
            M2Scenario.Create("c", "video", new { title = "Coastline" }),
            M2Scenario.Create("p", "person", new { name = HiddenName, externalId1 = "nm0700200" }),
            M2Scenario.Create("a", "person", new { name = "Ada Plain" }));
        var (video, survivor, person, plain) = (ids["v"], ids["c"], ids["p"], ids["a"]);
        var versionId = await carla.AddVersionAsync(video, HashScenario.Hash(720), "Festival print");
        await cleo.ReportAsync(video, versionId, "This file is a different film.");
        // An open edit that drops the studio; a requirement for studios would send it to manual review.
        var openEdit = await cleo.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 1, new { title = HiddenTitle, externalId1 = "tt0700100" }));

        // Reviewers hide the video's title, the person's name and IMDb ID; the person is archived afterwards.
        var subjects = new List<string>();
        foreach (var (record, field) in new[] { (video, "title"), (person, "name"), (person, "externalId1") })
        {
            subjects.Add((await rhea.ReportFieldAsync(record, field, "This value is a slur.")).Str("subjectKey"));
        }
        foreach (var subject in subjects)
        {
            await mona.DecideAsync(subject, "hide", "Breaks the share rules.");
        }
        await mona.ArchiveAsync(person, "Placeholder entry.");
        await mona.ArchiveAsync(plain, "Duplicate entry.");
        await rhea.FailAsync(HttpMethod.Get, $"/api/web/records/{video}", null, HttpStatusCode.NotFound);

        // Claim holders: a withheld record is neither named nor identified, whether published or archived.
        var claims = await cleo.PreviewAsync(await cleo.CreateDraftAsync(
            M2Scenario.Create("nv", "video", new { title = "Second reel", externalId1 = "tt0700100" }),
            M2Scenario.Create("np", "person", new { name = "Other Hale", externalId1 = "nm0700200" })));
        foreach (var reference in new[] { "nv", "np" })
        {
            var issue = Assert.Single(claims.Errors, e => e.Code == "external_id_taken" && e.Ref == reference);
            var holder = issue.Holder!;
            Assert.Equal("unavailable_record", holder.Str("kind"));
            Assert.Null(holder["recordId"]);
            Assert.Null(holder["name"]);
        }
        var claimText = Text(claims);
        Assert.All(new[] { video, person, HiddenTitle, HiddenName }, s => Assert.DoesNotContain(s, claimText, StringComparison.Ordinal));

        // Archived link targets: a withheld archived person reads like a person that does not exist; a visible one is named.
        var linksDraft = await cleo.CreateDraftAsync(
            M2Scenario.Create("o1", "studio", new { name = "Hale Films", ownerPersonId = person }),
            M2Scenario.Create("o2", "studio", new { name = "Plain Films", ownerPersonId = plain }));
        var links = await cleo.PostAsync<JsonObject>($"/api/web/contributions/drafts/{linksDraft.Id}/preview", new { version = linksDraft.Version });
        var linkErrors = links["errors"]!.AsArray();
        Assert.Equal("unknown_reference", Assert.Single(linkErrors, e => e.Str("ref") == "o1").Str("code"));
        var archivedLink = Assert.Single(linkErrors, e => e.Str("ref") == "o2")!;
        Assert.Equal(("archived_reference", "Ada Plain"), (archivedLink.Str("code"), archivedLink["target"].Str("name")));
        Assert.DoesNotContain(HiddenName, links.ToJsonString(), StringComparison.Ordinal);

        // The archival preview: members get 404 for a withheld record; Moderators, who review restrictions, get it.
        await cleo.FailAsync(HttpMethod.Get, $"/api/web/records/{video}/archival-preview", null, HttpStatusCode.NotFound);
        Assert.Equal(HiddenTitle, (await mona.GetAsync<JsonObject>($"/api/web/records/{video}/archival-preview")).Str("title"));

        // Own match reports: the reporter learns no title or label of a withheld video and cannot act on its matches.
        var ownReports = await cleo.GetAsync<JsonObject>("/api/web/match-reports");
        var own = Assert.Single(ownReports["items"]!.AsArray())!;
        Assert.True(own["noLongerPublished"]!.GetValue<bool>());
        Assert.Null(own["videoTitle"]);
        Assert.Null(own["versionLabel"]);
        Assert.DoesNotContain(HiddenTitle, ownReports.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("match_not_found", (await carla.FailAsync(HttpMethod.Post, $"/api/web/records/{video}/versions/{versionId}/confirm", new { }, HttpStatusCode.NotFound)).Code);
        var otherVersion = await carla.AddVersionAsync(survivor, HashScenario.Hash(721));
        Assert.Equal("record_not_found", Assert.Single((await cleo.FailAsync(HttpMethod.Post, $"/api/web/records/{survivor}/versions/{otherVersion}/reports",
            new { explanation = "This is the other reel.", suggestedVideoId = video }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);

        // Requirement previews name a proposal on a withheld record by the record ID.
        var requirements = await admin.PostJsonAsync($"{ProfileScenario.RequirementsPath}/preview", new { requirements = new { video = new[] { "studioIds" } } });
        var affected = Assert.Single(requirements["openProposals"]!["items"]!.AsArray())!;
        Assert.Equal((openEdit.ToString(), video), (affected.Str("submissionId"), affected.Str("title")));
        Assert.DoesNotContain(HiddenTitle, requirements.ToJsonString(), StringComparison.Ordinal);

        // An archived correction removes a hidden value but cannot set it again; the restriction stays active.
        var correction = await mona.GetAsync<JsonObject>($"/api/web/moderation/records/{person}/archived-correction");
        Assert.Equal("nm0700200", correction["fields"]!.AsArray().Single(f => f.Str("field") == "externalId1")!["value"]!.GetValue<string>());
        await cleo.FailAsync(HttpMethod.Get, $"/api/web/moderation/records/{person}/archived-correction", null, HttpStatusCode.Forbidden);
        await mona.CorrectArchivedAsync(person, 1, new JsonObject { ["externalId1"] = null }, "Obsolete ID.");
        var reintroduced = await ArchiveScenario.ExpectAsync(mona.TryCorrectArchivedAsync(person, 2, new JsonObject { ["externalId1"] = "nm0700200" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(("fields.externalId1", "content_restricted"), (Assert.Single(reintroduced.Fields!).Field, reintroduced.Fields![0].Code));
        Assert.Equal(2L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM content_restrictions WHERE record_id = '{person}' AND lifted_at IS NULL"));

        // A direct reactivation keeps the person withheld.
        await mona.ReactivateAsync(person, "Needed again.");
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, person));
        await rhea.FailAsync(HttpMethod.Get, $"/api/web/records/{person}", null, HttpStatusCode.NotFound);
        Assert.DoesNotContain(person, (await rhea.GetAsync<JsonObject>("/api/web/catalog/people")).ToJsonString(), StringComparison.Ordinal);

        // A merge moves the hidden title with the record: the survivor stays visible, and the old title it keeps as an
        // alternative stays hidden.
        await cleo.WithdrawAsync(openEdit);
        var plan = await mona.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = survivor, retiredId = video });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await mona.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = survivor,
            retiredId = video,
            reason = "Same film twice.",
            previewToken = plan.Str("previewToken"),
        }));
        Assert.Contains(HiddenTitle, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document::text FROM records WHERE id = '{survivor}'"), StringComparison.Ordinal);
        var merged = await rhea.RecordAsync(survivor);
        Assert.Equal("Coastline", merged.Str("title"));
        Assert.DoesNotContain(HiddenTitle, merged.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(HiddenTitle, (await rhea.RecordAsync(video)).ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(survivor, (await rhea.GetAsync<JsonObject>($"/api/web/catalog/videos?q={Uri.EscapeDataString("Gallowmere")}")).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM content_restrictions WHERE record_id = '{survivor}' AND lifted_at IS NULL"));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    [Trait("Case", "M3-08")]
    public async Task Version_labels_are_not_reportable_and_version_corrections_keep_hidden_content_hidden()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, cleo, rhea) = (world.Admin, world.Cleo, world.Reader);
        const string Abuse = "Quillwort insults about a named neighbour";
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Night ferry", description = Abuse })))["v"];
        var versionId = await world.Carla.AddVersionAsync(video, HashScenario.Hash(730), "Theatrical cut");
        await admin.DecideAsync((await rhea.ReportFieldAsync(video, "description")).Str("subjectKey"), "hide", "Insults a private person.");

        // A version label is not a field of the record (decision record 0021, proposed decision 9).
        foreach (var field in new[] { "versions", "versionLabel", "label" })
        {
            Assert.Equal("invalid_field", Assert.Single((await rhea.FailAsync(HttpMethod.Post, ContentReportScenario.Reports,
                new { kind = "field", recordId = video, field, explanation = "The label is offensive." }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);
        }

        object Correction(int baseRevision, JsonObject document, string label) => new
        {
            @ref = video,
            type = "video",
            action = "edit",
            baseRevision,
            document,
            versionCorrections = new[] { new { versionId, label } },
        };

        // A correction of the label from the visible document keeps the hidden description stored and out of every view.
        var draft = await cleo.CreateDraftAsync(Correction(1, await cleo.RecordAsync(video), "Director's cut"));
        var draftView = await cleo.GetAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}");
        var preview = await cleo.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        Assert.Empty(preview["errors"]!.AsArray());
        var submitted = await cleo.PreviewAndSubmitAsync(draft);
        var review = await admin.ReviewAsync(submitted.SubmissionId!.Value);
        await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        Assert.Equal(Abuse, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document->>'description' FROM records WHERE id = '{video}'"));
        Assert.Equal("Director's cut", (await rhea.VisibleVersionsAsync(video))!.Single(v => v.Id == versionId).Label);
        var history = await admin.GetAsync<JsonObject>($"/api/web/records/{video}/history");
        Assert.Contains(history["entries"]!.AsArray(), e => e!["versionChanges"]?["corrected"] is JsonArray { Count: 1 });
        var own = await cleo.OwnAsync(submitted.SubmissionId!.Value);
        foreach (var (view, text) in new[] { ("draft", draftView.ToJsonString()), ("preview", preview.ToJsonString()), ("review", review.ToJsonString()),
            ("own submission", own.ToJsonString()), ("record", (await rhea.RecordAsync(video)).ToJsonString()),
            ("history", (await rhea.GetAsync<JsonObject>($"/api/web/records/{video}/history")).ToJsonString()) })
        {
            Assert.False(text.Contains("Quillwort", StringComparison.Ordinal), $"The {view} shows the hidden description: {text}");
        }

        // Once a new description replaced the hidden one, a correction cannot carry the hidden value back in its document.
        var replaced = await admin.RecordAsync(video);
        replaced["description"] = "A calm crossing at night.";
        await admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 2, replaced));
        var visible = await cleo.RecordAsync(video);
        visible["description"] = Abuse;
        var refused = await cleo.PreviewAsync(await cleo.CreateDraftAsync(Correction(3, visible, "Festival cut")));
        Assert.Contains(refused.Errors, e => e.Code == "content_restricted" && e.Field == "description");
    }
}
