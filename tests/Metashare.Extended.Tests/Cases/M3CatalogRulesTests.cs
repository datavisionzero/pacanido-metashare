using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Settings;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// External ID claims and share requirements through the real web API (M3-02). Claims are held in PostgreSQL by open
/// proposals and by published and archived records; archival and reactivation run through the real moderation
/// endpoints, and permanent deletion through the archive retention worker.
/// </summary>
public sealed class M3CatalogRulesTests(PostgresFixture postgres)
{
    private static object Person(string reference, object document) => M2Scenario.Create(reference, "person", document);

    private static async Task<M2World> FilmShareAsync(TestShare share)
    {
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        return world;
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task Open_proposals_and_records_claim_ids_distinct_by_system_type_case_and_leading_zeros()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);

        // Carla's open proposal claims the IMDb ID.
        var carlas = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Ada Lovelace", externalId1 = "nm0001" }));
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{carlas}' AND external_id = 'nm0001'"));

        // Cleo sees only that another open submission claims it, without whose.
        var pending = await world.Cleo.PreviewAsync(await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Ada L.", externalId1 = "nm0001" })));
        var issue = Assert.Single(pending.Errors);
        Assert.Equal(("external_id_pending", "new-1", "externalId1"), (issue.Code, issue.Ref, issue.Field));
        Assert.DoesNotContain("carla", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(carlas.ToString(), issue.Message, StringComparison.OrdinalIgnoreCase);
        // The holder is only a neutral marker: no submission, member, record, or title.
        Assert.Equal("""{"kind":"pending_proposal"}""", issue.Holder!.ToJsonString());
        Assert.Null(pending.PreviewToken);

        // Another case, other leading zeros, another system, and another record type are all different IDs.
        var cleos = await world.Cleo.SubmitForReviewAsync(
            Person("new-1", new { name = "Grace Hopper", externalId1 = "NM0001" }),
            Person("new-2", new { name = "Mary Somerville", externalId1 = "nm001", externalId2 = "nm0001" }),
            M2Scenario.Create("new-3", "video", new { title = "Engines", externalId1 = "nm0001" }));
        Assert.Equal(4, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{cleos}'"));

        // Approval moves Carla's claim to the published record.
        var ada = (await world.Admin.ApproveAsync(carlas, 1)).RecordIds!["new-1"];
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{carlas}'"));
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ada}' AND external_id = 'nm0001' AND system = 'imdb'"));
        var taken = Assert.Single((await world.Cleo.PreviewAsync(await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Ada", externalId1 = "nm0001" })))).Errors);
        Assert.Equal("external_id_taken", taken.Code);
        Assert.Contains(ada, taken.Message, StringComparison.Ordinal);
        // A published holder is named with its type and display name.
        Assert.Equal(("record", ada, "person", "published", "Ada Lovelace"), (taken.Holder!["kind"]!.GetValue<string>(), taken.Holder["recordId"]!.GetValue<string>(),
            taken.Holder["type"]!.GetValue<string>(), taken.Holder["state"]!.GetValue<string>(), taken.Holder["name"]!.GetValue<string>()));

        // A real archival keeps the claim, and so does the reactivation that brings the record back.
        await world.Admin.ArchiveAsync(ada, "Archived while its sources are checked.");
        var archived = Assert.Single((await world.Cleo.PreviewAsync(await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Ada", externalId1 = "nm0001" })))).Errors);
        Assert.Equal("external_id_taken", archived.Code);
        Assert.Contains("archived", archived.Message, StringComparison.Ordinal);
        // An archived holder is named by ID and type only.
        Assert.Equal($$"""{"kind":"record","recordId":"{{ada}}","type":"person","state":"archived"}""", archived.Holder!.ToJsonString());
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ada}'"));
        await world.Admin.ReactivateAsync(ada, "The sources confirm the record.");
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ada}' AND external_id = 'nm0001'"));
        Assert.Equal("external_id_taken", Assert.Single((await world.Cleo.PreviewAsync(await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Ada", externalId1 = "nm0001" })))).Errors).Code);

        // Withdrawal and rejection release every claim of the submission.
        await world.Cleo.WithdrawAsync(cleos);
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{cleos}'"));
        var rejected = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Grace Hopper", externalId1 = "NM0001" }));
        await world.Admin.RejectAsync(rejected, 1);
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{rejected}'"));
        await world.Cleo.SubmitForReviewAsync(Person("new-1", new { name = "Grace Hopper", externalId1 = "NM0001" }));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task An_edit_keeps_its_own_ids_and_can_move_an_id_between_records_of_one_proposal()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            Person("new-1", new { name = "Ada Lovelace", externalId1 = "nm0001" }),
            Person("new-2", new { name = "Charles Babbage" }));

        // Moving the ID from Ada to Charles in one proposal is allowed; the published claims follow the documents.
        await world.Admin.PublishDirectlyAsync(
            M2Scenario.Edit(ids["new-1"], "person", 1, new { name = "Ada Lovelace", description = "Mathematician" }),
            M2Scenario.Edit(ids["new-2"], "person", 1, new { name = "Charles Babbage", externalId1 = "nm0001" }));
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ids["new-2"]}' AND external_id = 'nm0001'"));
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ids["new-1"]}'"));

        // A Contributor's edit that keeps the ID claims nothing new.
        var edit = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["new-2"], "person", 2, new { name = "Charles Babbage", externalId1 = "nm0001", description = "Engineer" }));
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{edit}'"));
        await world.Admin.ApproveAsync(edit, 1);
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ids["new-2"]}'"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task Concurrent_proposals_cannot_claim_the_same_id()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);

        for (var round = 0; round < 5; round++)
        {
            var id = $"Q{round}00";
            var drafts = new List<(MemberClient Member, DraftDto Draft, PreviewDto Preview)>();
            foreach (var member in new[] { world.Carla, world.Cleo })
            {
                var draft = await member.CreateDraftAsync(Person("new-1", new { name = $"{member.Username} {round}", externalId2 = id }));
                var preview = await member.PreviewAsync(draft);
                Assert.Empty(preview.Errors);
                drafts.Add((member, draft, preview));
            }

            // Both previews were clean; both submit at once.
            var responses = await Task.WhenAll(drafts.Select(d => d.Member.SendAsync(HttpMethod.Post,
                $"/api/web/contributions/drafts/{d.Draft.Id}/submit", new { version = d.Draft.Version, previewToken = d.Preview.PreviewToken })));
            try
            {
                Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
                var loser = Assert.Single(responses, r => r.StatusCode != HttpStatusCode.Created);
                var error = await MemberClient.ReadError(loser, loser.StatusCode);
                // Either both evaluated before either claimed and the primary key decided (409), or the loser's
                // evaluation already saw the winner's claim (422 with the pending claim on the field).
                Assert.True(
                    (loser.StatusCode == HttpStatusCode.Conflict && error.Code == "external_id_taken")
                    || (loser.StatusCode == HttpStatusCode.UnprocessableEntity && error.Fields!.Single().Code == "external_id_pending"),
                    $"{loser.StatusCode} {error.Code}");
                Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"external_id = '{id}'"));
            }
            finally
            {
                foreach (var response in responses)
                {
                    response.Dispose();
                }
            }
        }
        Assert.Equal(5, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM submissions WHERE status = 'pending'"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task A_missed_correction_deadline_releases_the_claim_exactly_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);
        var carlas = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Ada Lovelace", externalId1 = "nm0007" }));
        await world.Admin.RequestChangesAsync(carlas, 1);

        // While corrections are outstanding the claim stays.
        share.Clock.Advance(TimeSpan.FromHours(47));
        await share.RunDueActionsAsync();
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{carlas}'"));

        share.Clock.Advance(TimeSpan.FromHours(1));
        await share.RunDueActionsAsync();
        Assert.Equal("closed", (await world.Carla.OwnAsync(carlas))["status"]!.GetValue<string>());
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, "external_id = 'nm0007'"));

        // Cleo claims the released ID. A repeated run and a stale closure of Carla's submission leave her claim alone.
        var cleos = await world.Cleo.SubmitForReviewAsync(Person("new-1", new { name = "Ada King", externalId1 = "nm0007" }));
        share.Clock.Advance(TimeSpan.FromHours(48));
        await share.RunDueActionsAsync();
        await using (var scope = share.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MetashareDbContext>();
            var closer = scope.ServiceProvider.GetRequiredService<SubmissionCloser>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.False(await closer.CloseAsync(carlas, SubmissionStatuses.Closed, CloseReasons.CorrectionDeadline, null, null, CancellationToken.None));
            await transaction.CommitAsync();
        }
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{cleos}' AND external_id = 'nm0007'"));
        Assert.Equal(1, await ProfileScenario.ClaimCountAsync(share, "external_id = 'nm0007'"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task A_newly_required_studio_keeps_old_videos_editable_but_no_edit_can_clear_the_last_studio()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("new-s", "studio", new { name = "North Light" }),
            M2Scenario.Create("new-1", "video", new { title = "Without studio" }),
            M2Scenario.Create("new-2", "video", new { title = "With studio", studioIds = new[] { "new-s" } }));

        // None at first; Administrators only; impossible settings are refused per field.
        var initial = await world.Admin.GetAsync<JsonObject>(ProfileScenario.RequirementsPath);
        Assert.Empty(initial["requirements"]!.AsObject());
        Assert.Equal(HttpStatusCode.Forbidden, await world.Carla.StatusAsync(HttpMethod.Get, ProfileScenario.RequirementsPath));
        Assert.Equal(HttpStatusCode.Forbidden, await world.Carla.StatusAsync(HttpMethod.Put, ProfileScenario.RequirementsPath, new { requirements = new { video = new[] { "studioIds" } } }));
        var impossible = await world.Admin.FailAsync(HttpMethod.Put, ProfileScenario.RequirementsPath,
            new { requirements = new { category = new[] { "parentId" }, person = new[] { "genderId" }, video = new[] { "title" } } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(
            [("requirements.category[0]", "impossible_requirement"), ("requirements.person[0]", "field_not_enabled"), ("requirements.video[0]", "already_required")],
            impossible.Fields!.Select(f => (f.Field, f.Code)).Order());
        // The generic settings endpoint cannot change them.
        var generic = await world.Admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
            new { values = new JsonObject { [ShareSettings.CatalogRequirements.Key] = new JsonObject() } }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("unknown_setting", Assert.Single(generic.Fields!).Code);

        // Open proposals: a new video without a studio and an edit that clears a studio would fail the new requirement;
        // a new video with a studio and an edit of a video that never had one would not.
        var noStudio = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("n1", "video", new { title = "Open reel" }));
        var clearing = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["new-2"], "video", 1, new { title = "With studio", description = "Studio dropped." }));
        var withStudio = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("n2", "video", new { title = "Closed reel", studioIds = new[] { ids["new-s"] } }));
        var untouched = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["new-1"], "video", 1, new { title = "Without studio", description = "Still none." }));

        // The preview counts published videos that do not meet the new requirement and the open proposals it sends to manual review.
        var preview = await world.Admin.PostJsonAsync($"{ProfileScenario.RequirementsPath}/preview", new { requirements = new { video = new[] { "studioIds" } } });
        Assert.Equal(1, preview["incompletePublished"]!["video"]!["count"]!.GetValue<int>());
        Assert.Equal(ids["new-1"], preview["incompletePublished"]!["video"]!["ids"]![0]!.GetValue<string>());
        var affected = preview["openProposals"]!;
        Assert.Equal(2, affected["count"]!.GetValue<int>());
        Assert.Equal(new[] { (noStudio.ToString(), "Open reel"), (clearing.ToString(), "With studio") }.Order(),
            affected["items"]!.AsArray().Select(i => (i!["submissionId"]!.GetValue<string>(), i["title"]!.GetValue<string>())).Order());
        Assert.Equal(0, (await world.Admin.PostJsonAsync($"{ProfileScenario.RequirementsPath}/preview", new { requirements = new { } }))["openProposals"]!["count"]!.GetValue<int>());
        await world.Admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds") });
        // Saving flags exactly the proposals the preview named.
        foreach (var (submission, flagged) in new[] { (noStudio, true), (clearing, true), (withStudio, false), (untouched, false) })
        {
            Assert.Equal(flagged, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE id = '{submission}' AND manual_review_requirement = 'conflict_found'") == 1);
        }
        foreach (var submission in new[] { noStudio, clearing, withStudio, untouched })
        {
            await (submission == noStudio || submission == withStudio ? world.Carla : world.Cleo).WithdrawAsync(submission);
        }
        Assert.Equal(1, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action = 'setting.changed' AND subject_id = 'catalog.requirements'"));

        // A new video needs a studio.
        var missing = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(CatalogScenario.NewVideo("Fresh")));
        Assert.Equal(("requirement_missing", "studioIds"), (Assert.Single(missing.Errors).Code, missing.Errors[0].Field));

        // An older incomplete video stays editable, with a warning.
        var correctionDraft = await world.Carla.CreateDraftAsync(
            M2Scenario.Edit(ids["new-1"], "video", 1, new { title = "Without studio", description = "Corrected" }));
        var correction = await world.Carla.PreviewAsync(correctionDraft);
        Assert.Empty(correction.Errors);
        Assert.Contains(correction.Warnings, w => w.Code == "requirement_missing" && w.Field == "studioIds");
        Assert.Equal("submitted", (await world.Carla.PreviewAndSubmitAsync(correctionDraft)).Outcome);

        // The last studio of a video cannot be removed; replacing it is fine.
        var cleared = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(
            M2Scenario.Edit(ids["new-2"], "video", 1, new { title = "With studio" })));
        Assert.Equal(("requirement_cleared", "studioIds"), (Assert.Single(cleared.Errors).Code, cleared.Errors[0].Field));

        // Requirements belong to the share, never to the profile download.
        var (_, _, file) = await world.Reader.DownloadAsync("/api/web/profile/export");
        Assert.DoesNotContain("studioIds", file!.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(file["requirements"]);
        Assert.Equal(new JsonArray("studioIds").ToJsonString(), (await world.Reader.ActiveProfileAsync())["requirements"]!["video"]!.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M3-01")]
    public async Task The_settings_api_rejects_an_empty_share_name()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        foreach (var value in new JsonNode?[] { "", null })
        {
            var error = await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings",
                new { values = new JsonObject { [ShareSettings.ShareName.Key] = value } }, HttpStatusCode.UnprocessableEntity);
            Assert.Equal((ShareSettings.ShareName.Key, "invalid_value"), (Assert.Single(error.Fields!).Field, error.Fields![0].Code));
        }
    }
    [Fact]
    [Trait("Case", "M3-01")]
    public async Task Names_are_unique_per_type_and_categories_among_siblings_and_the_hierarchy_holds_against_published_records()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        // One name across types and under different parents publishes.
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("live", "category", new { name = "Live" }),
            M2Scenario.Create("music", "category", new { name = "Music" }),
            M2Scenario.Create("music-live", "category", new { name = "Live", parentId = "music" }),
            M2Scenario.Create("tag", "tag", new { name = "Live" }),
            M2Scenario.Create("studio", "studio", new { name = "Live" }),
            M2Scenario.Create("genre", "genre", new { name = "Live" }),
            M2Scenario.Create("drama", "category", new { name = "Drama" }));

        async Task<List<(string Code, string? Field)>> ErrorsAsync(params object[] items) =>
            [.. (await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(items))).Errors.Select(e => (e.Code, e.Field))];

        // The same name at the top level or under the same parent is taken, whatever its case and spacing.
        Assert.Contains(("name_taken", "name"), await ErrorsAsync(M2Scenario.Create("x", "category", new { name = " live " })));
        Assert.Contains(("name_taken", "name"), await ErrorsAsync(M2Scenario.Create("x", "category", new { name = "LIVE", parentId = ids["music"] })));
        Assert.Contains(("name_taken", "name"), await ErrorsAsync(M2Scenario.Create("x", "tag", new { name = "live" })));
        // Under another parent it is free; only the likely-duplicate check asks for an explanation.
        Assert.Equal([("explanation_required", "explanation")], await ErrorsAsync(
            M2Scenario.Create("jazz", "category", new { name = "Jazz" }),
            M2Scenario.Create("jazz-live", "category", new { name = "Live", parentId = "jazz" })));

        // Two levels only: no grandchild of a published child, and a parent with children cannot become a child.
        Assert.Contains("category_depth", (await ErrorsAsync(M2Scenario.Create("x", "category", new { name = "Encores", parentId = ids["music-live"] }))).Select(e => e.Code));
        Assert.Contains("category_depth", (await ErrorsAsync(M2Scenario.Edit(ids["music"], "category", 1, new { name = "Music", parentId = ids["live"] }))).Select(e => e.Code));
        // Two published top categories pointing at each other in one proposal form a cycle.
        var cycle = await ErrorsAsync(
            M2Scenario.Edit(ids["live"], "category", 1, new { name = "Live", parentId = ids["drama"] }),
            M2Scenario.Edit(ids["drama"], "category", 1, new { name = "Drama", parentId = ids["live"] }));
        Assert.Contains("category_cycle", cycle.Select(e => e.Code));
        // Nothing of the refused proposals was published.
        Assert.Equal(7L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM record_revisions"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task A_revision_moves_the_proposals_claim_and_an_approval_cannot_clear_the_last_required_studio()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);

        // Carla's proposal claims nm0100; her revision after a change request claims nm0101 instead.
        var submission = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Ida Lupino", externalId1 = "nm0100" }));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{submission}' AND external_id = 'nm0100'"));
        await world.Admin.RequestChangesAsync(submission, 1, "The IMDb ID points to another person.");
        await world.Carla.ReviseAsync(submission, 1, Person("new-1", new { name = "Ida Lupino", externalId1 = "nm0101" }));
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, "external_id = 'nm0100'"));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{submission}' AND external_id = 'nm0101'"));
        Assert.DoesNotContain((await world.Cleo.PreviewAsync(await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Ida L.", externalId1 = "nm0100" })))).Errors,
            e => e.Code is "external_id_taken" or "external_id_pending");

        // A video with a studio, then the studio becomes required; an edit that drops the last studio is refused at approval too.
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Filmakers" }),
            M2Scenario.Create("v", "video", new { title = "The Hitch-Hiker", studioIds = new[] { "s" } }));
        var clearing = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["v"], "video", 1, new { title = "The Hitch-Hiker", description = "Studio dropped." }));
        await world.Admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds") });
        using (var refused = await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{clearing}/approve", new { revision = 1 }))
        {
            Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("requirement_cleared", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal([ids["s"]], (await world.Reader.RecordAsync(ids["v"]))["studioIds"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal("pending", (await world.Cleo.OwnAsync(clearing))["status"]!.GetValue<string>());
    }
}
