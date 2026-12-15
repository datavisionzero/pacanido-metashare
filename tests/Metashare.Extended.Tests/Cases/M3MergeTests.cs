using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-13 (and the merge part of M3-18) through the web endpoints: a Moderator or Administrator previews the merge of
/// two published duplicates with a choice per conflicting field, confirms it with a reason, and the survivor keeps the
/// distinct associations and every hash record; external ID claims and incoming links move; the retired ID resolves to
/// the survivor in the web API and the Metadata Source API; open submissions that target the retired record close; and
/// stale, locked, and racing merges and edits are rejected in PostgreSQL without partial results.
/// </summary>
public sealed class M3MergeTests(PostgresFixture postgres)
{
    private const string Merges = "/api/web/review/merges";

    private static Task<JsonObject> PreviewAsync(MemberClient member, string survivorId, string retiredId, object? choices = null) =>
        member.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId, retiredId, choices });

    private static Task<HttpResponseMessage> TryMergeAsync(MemberClient member, JsonObject preview, object? choices = null, string? reason = "Both records describe the same work.") =>
        member.SendAsync(HttpMethod.Post, Merges, new
        {
            survivorId = preview["survivor"]!["id"]!.GetValue<string>(),
            retiredId = preview["retired"]!["id"]!.GetValue<string>(),
            choices,
            reason,
            previewToken = preview["previewToken"]?.GetValue<string>(),
        });

    private static async Task<JsonObject> MergeAsync(MemberClient member, string survivorId, string retiredId, object? choices = null, string reason = "Both records describe the same work.")
    {
        var preview = await PreviewAsync(member, survivorId, retiredId, choices);
        Assert.True(preview["previewToken"] is not null, preview.ToJsonString());
        return await M2Scenario.ReadCreatedAsync<JsonObject>(await TryMergeAsync(member, preview, choices, reason));
    }

    private static string[] Codes(JsonNode? issues) => [.. issues!.AsArray().Select(i => i!["code"]!.GetValue<string>())];

    private static Task<long> CountAsync(TestShare share, string sql) => ReviewScenario.CountAsync(share, sql);

    private static async Task<HttpStatusCode> StatusOf(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return response.StatusCode;
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Merging_two_videos_combines_the_chosen_fields_keeps_every_hash_record_and_resolves_the_retired_id()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Lena Brook" }),
            M2Scenario.Create("s1", "studio", new { name = "North Pier" }),
            M2Scenario.Create("s2", "studio", new { name = "Gull Island" }),
            M2Scenario.Create("a", "video", new { title = "Lighthouse keeper", description = "Keeper text", studioIds = new[] { "s1" }, credits = new[] { new { personId = "p", role = "Actor" } } }),
            M2Scenario.Create("b", "video", new
            {
                title = "The lighthouse keeper",
                description = "Other text",
                recordedOn = "2025-06-01",
                externalId1 = "tt0100001",
                studioIds = new[] { "s1", "s2" },
                credits = new[] { new { personId = "p", role = "Actor" }, new { personId = "p", role = "Director" } },
            }));
        var (a, b) = (ids["a"], ids["b"]);

        // File versions with confirmations, a pending report, and a block on the retired video; one version on the survivor.
        await world.Carla.AddVersionAsync(a, HashScenario.Hash(70));
        var confirmed = await world.Carla.AddVersionAsync(b, HashScenario.Hash(71));
        var reported = await world.Carla.AddVersionAsync(b, HashScenario.Hash(72));
        var blocked = await world.Carla.AddVersionAsync(b, HashScenario.Hash(73));
        await world.Cleo.ConfirmAsync(b, confirmed);
        var reportId = await world.Cleo.ReportAsync(b, reported, "This might be the trailer.");
        await world.Cleo.ReportAsync(b, blocked, "Known collision.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(73)), new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        const string evidence = """
            SELECT (SELECT count(*) FROM hash_associations) || '|' || (SELECT count(*) FROM hash_confirmations) || '|' || (SELECT count(*) FROM hash_reports)
              || '|' || (SELECT count(*) FROM hash_blocks) || '|' || (SELECT count(*) FROM video_versions)
            """;
        var before = await DatabaseSnapshot.ScalarAsync<string>(share.Database, evidence);

        // Only reviewers merge. The preview shows each field and requires a choice for the conflicting description.
        await world.Carla.FailAsync(HttpMethod.Post, $"{Merges}/preview", new { survivorId = a, retiredId = b }, HttpStatusCode.Forbidden);
        var open = await PreviewAsync(moderator, a, b);
        Assert.Null(open["previewToken"]);
        Assert.Equal(["choices.fields.description"], open["unresolved"]!.AsArray().Select(u => u!["field"]!.GetValue<string>()));
        var fields = open["fields"]!.AsArray().ToDictionary(f => f!["field"]!.GetValue<string>(), f => f!["status"]!.GetValue<string>());
        Assert.Equal(("name", "conflict", "retired_only", "retired_only", "combined", "combined"),
            (fields["title"], fields["description"], fields["recordedOn"], fields["externalId1"], fields["studioIds"], fields["credits"]));
        Assert.Equal((1, 100), (open["versions"]!["survivor"]!.GetValue<int>(), open["versions"]!["limit"]!.GetValue<int>()));

        var choices = new { fields = new { description = "retired" } };
        var preview = await PreviewAsync(moderator, a, b, choices);
        Assert.NotNull(preview["previewToken"]);
        Assert.Empty(preview["errors"]!.AsArray());
        Assert.Equal("reason", Assert.Single((await MemberClient.ReadError(await TryMergeAsync(moderator, preview, choices, reason: " "), HttpStatusCode.UnprocessableEntity)).Fields!).Field);
        // A confirmation must repeat the previewed choices.
        Assert.Equal("merge_choices_required", (await MemberClient.ReadError(await TryMergeAsync(moderator, preview, choices: null), HttpStatusCode.Conflict)).Code);
        var result = await M2Scenario.ReadCreatedAsync<JsonObject>(await TryMergeAsync(moderator, preview, choices, "Same film, catalogued twice by different members."));
        Assert.Equal((a, b, 2, 3), (result["survivorId"]!.GetValue<string>(), result["retiredId"]!.GetValue<string>(),
            result["survivorRevision"]!.GetValue<int>(), result["movedVersions"]!.GetValue<int>()));

        // The survivor holds the combined document; overlapping roles appear once and distinct roles stay.
        var survivor = await world.Reader.GetAsync<JsonObject>($"/api/web/records/{a}");
        var document = survivor["document"]!;
        Assert.Equal(("Lighthouse keeper", "Other text", "2025-06-01", "tt0100001"), (document["title"]!.GetValue<string>(), document["description"]!.GetValue<string>(),
            document["recordedOn"]!.GetValue<string>(), document["externalId1"]!.GetValue<string>()));
        Assert.Equal("""["The lighthouse keeper"]""", document["alternativeTitles"]!.ToJsonString());
        Assert.Equal($"""["{ids["s1"]}","{ids["s2"]}"]""", document["studioIds"]!.ToJsonString());
        Assert.Equal($$"""[{"role":"Actor","personId":"{{ids["p"]}}"},{"role":"Director","personId":"{{ids["p"]}}"}]""", document["credits"]!.ToJsonString());
        Assert.Equal(3, survivor["versions"]!.AsArray().Count);

        // Every hash record moved with its association, unchanged; the external ID claim belongs to the survivor.
        Assert.Equal(before, await DatabaseSnapshot.ScalarAsync<string>(share.Database, evidence));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE video_id = '{b}'"));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM hash_blocks k JOIN hash_associations h ON h.id = k.association_id WHERE h.video_id = '{a}'"));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM hash_confirmations c JOIN hash_associations h ON h.id = c.association_id WHERE h.video_id = '{a}' AND c.removed_at IS NULL"));
        Assert.Equal("open", await HashScenario.ReportStatusAsync(share, reportId));
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{a}' AND external_id = 'tt0100001'"));
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{b}'"));
        Assert.Equal("retired", await HashScenario.RecordStateAsync(share, b));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);

        // The retired ID resolves to the survivor: the web record page, link search, Source API search, and lookups.
        var resolved = await world.Reader.GetAsync<JsonObject>($"/api/web/records/{b}");
        Assert.Equal((a, b), (resolved["id"]!.GetValue<string>(), resolved["resolvedFrom"]!.GetValue<string>()));
        Assert.Equal([a], (await world.Reader.GetAsync<JsonObject>($"/api/web/records/search?type=video&q={b}"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<string>()));
        Assert.Equal([a], (await SourceApi.SearchAsync(api, new { collection = "videos", limit = 10, query = b })).Items.Select(i => i["video"]!["id"]!.GetValue<string>()));
        var (status, match) = await SourceApi.LookupAsync(api, HashScenario.Hash(71));
        Assert.Equal((HttpStatusCode.OK, a), (status, match!["document"]!["video"]!["id"]!.GetValue<string>()));
        Assert.DoesNotContain((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 100 })).Items, i => i["video"]!["id"]!.GetValue<string>() == b);

        // The history records the merge; the reason is for reviewers. The audit log has the moderation action.
        var history = await moderator.GetAsync<JsonObject>($"/api/web/records/{a}/history");
        var merge = Assert.Single(history["merges"]!.AsArray())!;
        Assert.Equal((b, "mona", "Same film, catalogued twice by different members."), (merge["retiredId"]!.GetValue<string>(),
            merge["mergedBy"]!["username"]!.GetValue<string>(), merge["reason"]!.GetValue<string>()));
        Assert.Equal("merge", history["entries"]![0]!["kind"]!.GetValue<string>());
        Assert.Null((await world.Reader.GetAsync<JsonObject>($"/api/web/records/{a}/history"))["merges"]![0]!["reason"]);
        Assert.Equal(a, (await moderator.GetAsync<JsonObject>($"/api/web/records/{b}/history"))["mergedInto"]!.GetValue<string>());
        await world.Reader.FailAsync(HttpMethod.Get, $"/api/web/records/{b}/history", null, HttpStatusCode.NotFound);
        var entry = Assert.Single((await world.Admin.AuditAsync("moderation.duplicates_merged")).Items);
        Assert.Equal(("mona", a, b), (entry.Actor!.Username, entry.Subject!.Id, entry.Details!["result"]!["retiredId"]!.GetValue<string>()));
        Assert.Contains("Same film", entry.Details!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        var list = await moderator.GetAsync<JsonObject>($"{Merges}?recordId={b}");
        Assert.Equal(result["mergeId"]!.GetValue<string>(), list["items"]![0]!["id"]!.GetValue<string>());
        await world.Reader.FailAsync(HttpMethod.Get, Merges, null, HttpStatusCode.Forbidden);

        // A second merge of the retired record is refused; the survivor can still be edited normally.
        Assert.Equal("record_not_published", (await moderator.FailAsync(HttpMethod.Post, $"{Merges}/preview", new { survivorId = a, retiredId = b }, HttpStatusCode.Conflict)).Code);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(a, "video", 2, new { title = "Lighthouse keeper" }));
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Merging_people_repoints_incoming_links_resolves_pending_links_and_closes_requests_on_the_retired_record()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var people = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p1", "person", new { name = "Mara Quinn", alternativeNames = new[] { "M. Quinn" } }),
            M2Scenario.Create("p2", "person", new { name = "Mara Quin" }));
        var (p1, p2) = (people["p1"], people["p2"]);

        // A real archival request on the duplicate holds no record lock, so the person stays editable and linkable.
        var request = await world.Carla.RequestArchivalAsync(p2, "Please archive this duplicate.");
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM request_claims WHERE submission_id = '{request}' AND record_id = '{p2}'"));
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Quiet harbor", credits = new[] { new { personId = p2, role = "Actor" } } }),
            M2Scenario.Create("v2", "video", new { title = "Loud harbor", credits = new[] { new { personId = p1, role = "Actor" }, new { personId = p2, role = "Actor" } } }),
            M2Scenario.Create("st", "studio", new { name = "Quinn Pictures", ownerPersonId = p2 }));

        // A pending contribution links the retired person.
        var linking = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("new", "video", new { title = "Harbor at night", credits = new[] { new { personId = p2, role = "Director" } } }));

        var staleDraft = await world.Cleo.CreateDraftAsync(M2Scenario.Edit(p2, "person", 1, new { name = "Mara Q." }));

        var preview = await PreviewAsync(world.Admin, p1, p2);
        Assert.Equal((3, 1), (preview["incoming"]!["count"]!.GetValue<int>(), preview["closingSubmissions"]!.GetValue<int>()));
        var result = await M2Scenario.ReadCreatedAsync<JsonObject>(await TryMergeAsync(world.Admin, preview));
        Assert.Equal(new[] { ids["st"], ids["v1"], ids["v2"] }.Order(StringComparer.Ordinal), result["repointedRecordIds"]!.AsArray().Select(i => i!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal([request.ToString("D")], result["closedSubmissionIds"]!.AsArray().Select(i => i!.GetValue<string>()));

        // Incoming links point to the survivor, without duplicating an identical credit; each repoint is a merge revision.
        Assert.Equal($$"""[{"role":"Actor","personId":"{{p1}}"}]""", (await world.Reader.RecordAsync(ids["v1"]))["credits"]!.ToJsonString());
        Assert.Equal($$"""[{"role":"Actor","personId":"{{p1}}"}]""", (await world.Reader.RecordAsync(ids["v2"]))["credits"]!.ToJsonString());
        Assert.Equal(p1, (await world.Reader.RecordAsync(ids["st"]))["ownerPersonId"]!.GetValue<string>());
        Assert.Equal(["M. Quinn", "Mara Quin"], (await world.Reader.RecordAsync(p1))["alternativeNames"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("merge", (await world.Admin.GetAsync<JsonObject>($"/api/web/records/{ids["v1"]}/history"))["entries"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_links WHERE target_id = '{p2}'"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);

        // The request on the retired record closed without touching the survivor, and its author was told why.
        Assert.Equal("closed|record_merged", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status || '|' || closed_reason FROM submissions WHERE id = '{request}'"));
        Assert.Single(await world.Carla.NoticesAsync("submission_closed", request));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, p1));
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM request_claims"));
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_archivals"));
        // The survivor has no open archival request; a new request for it is an ordinary, separate decision.
        Assert.False((await world.Carla.GetAsync<JsonObject>($"/api/web/records/{p1}/archival-request"))["open"]!.GetValue<bool>());

        // The pending contribution resolves to the survivor at review and publishes the link to it.
        await world.Admin.ApproveAsync(linking, 1);
        var created = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT id FROM records WHERE document->>'title' = 'Harbor at night'");
        Assert.Equal($$"""[{"role":"Director","personId":"{{p1}}"}]""", (await world.Reader.RecordAsync(created!))["credits"]!.ToJsonString());

        // A draft that edits the retired record is refused and names the survivor; a new one cannot be started; links to it are rewritten.
        var draft = await world.Cleo.PreviewAsync(staleDraft);
        var error = Assert.Single(draft.Errors);
        Assert.Equal("record_merged", error.Code);
        Assert.Contains(p1, error.Message, StringComparison.Ordinal);
        Assert.Equal("record_not_found", Assert.Single((await world.Carla.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { M2Scenario.Edit(p2, "person", 1, new { name = "Mara Q." }) } }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);
        var linked = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(M2Scenario.Create("x", "video", new { title = "Harbor at dawn", credits = new[] { new { personId = p2, role = "Actor" } } })));
        Assert.Empty(linked.Errors);
        Assert.Contains(linked.Warnings, w => w.Code == "reference_merged");
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Stale_locked_mismatched_and_oversized_merges_are_rejected_without_changes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p1", "person", new { name = "Iris Vale" }),
            M2Scenario.Create("p2", "person", new { name = "Iris Vail" }),
            M2Scenario.Create("s", "studio", new { name = "Vale House" }),
            M2Scenario.Create("a", "video", new { title = "Tide tables" }),
            M2Scenario.Create("b", "video", new { title = "Tide tables (copy)" }));
        var (p1, p2) = (ids["p1"], ids["p2"]);
        await world.Admin.FailAsync(HttpMethod.Post, $"{Merges}/preview", new { survivorId = p1, retiredId = p1 }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("type_mismatch", (await world.Admin.FailAsync(HttpMethod.Post, $"{Merges}/preview", new { survivorId = p1, retiredId = ids["s"] }, HttpStatusCode.UnprocessableEntity)).Code);

        // A change of either record after the preview makes the confirmation stale.
        var stale = await PreviewAsync(world.Admin, p1, p2);
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(p1, "person", 1, new { name = "Iris Vale", description = "Painter." }));
        Assert.Equal("merge_outdated", (await MemberClient.ReadError(await TryMergeAsync(world.Admin, stale), HttpStatusCode.Conflict)).Code);

        // An open submission that edits the retired record locks it: preview error and refused confirmation.
        var fresh = await PreviewAsync(world.Admin, p1, p2);
        var pending = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(p2, "person", 1, new { name = "Iris Vail", description = "Sculptor." }));
        var locked = await PreviewAsync(world.Admin, p1, p2);
        Assert.Contains("record_locked", Codes(locked["errors"]));
        Assert.Null(locked["previewToken"]);
        Assert.Equal("records_locked", (await MemberClient.ReadError(await TryMergeAsync(world.Admin, fresh), HttpStatusCode.Conflict)).Code);
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, p2));
        Assert.StartsWith("pending/", await ReviewScenario.SubmissionStateAsync(share, pending), StringComparison.Ordinal);

        // Two videos with more than 100 versions together cannot be merged; nothing would be truncated.
        for (var i = 0; i < 51; i++)
        {
            await world.Carla.AddVersionAsync(ids["a"], HashScenario.Hash(200 + i));
        }
        for (var i = 0; i < 50; i++)
        {
            await world.Carla.AddVersionAsync(ids["b"], HashScenario.Hash(300 + i));
        }
        var oversized = await PreviewAsync(world.Admin, ids["a"], ids["b"]);
        Assert.Equal((101, 100), (oversized["versions"]!["total"]!.GetValue<int>(), oversized["versions"]!["limit"]!.GetValue<int>()));
        Assert.Contains("version_limit_reached", Codes(oversized["errors"]));
        Assert.Null(oversized["previewToken"]);
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_merges"));
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM records WHERE state = 'retired'"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Racing_merges_and_edits_of_either_record_never_both_apply()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "person", new { name = "Noor Ellis" }),
            M2Scenario.Create("b", "person", new { name = "Noor Elis" }),
            M2Scenario.Create("c", "person", new { name = "Pia Strand" }),
            M2Scenario.Create("d", "person", new { name = "Pia Strandt" }),
            M2Scenario.Create("e", "person", new { name = "Tom Rook" }),
            M2Scenario.Create("f", "person", new { name = "Tom Rooke" }));

        // A merge against a direct edit of the retired record, then against an edit of the survivor.
        foreach (var (survivor, retired, edited) in new[] { (ids["a"], ids["b"], ids["b"]), (ids["c"], ids["d"], ids["c"]) })
        {
            var preview = await PreviewAsync(moderator, survivor, retired);
            var draft = await world.Admin.CreateDraftAsync(M2Scenario.Edit(edited, "person", 1, new { name = edited == retired ? "Edited duplicate" : "Edited survivor" }));
            var draftPreview = await world.Admin.PreviewAsync(draft);
            var merge = StatusOf(TryMergeAsync(moderator, preview));
            var edit = StatusOf(world.Admin.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
                new { version = draft.Version, previewToken = draftPreview.PreviewToken }));
            var outcomes = await Task.WhenAll(merge, edit);
            Assert.True(outcomes.Count(s => s is HttpStatusCode.OK or HttpStatusCode.Created) == 1, string.Join(",", outcomes));
            var merged = outcomes[0] == HttpStatusCode.Created;
            Assert.Equal(merged ? "retired" : "published", await HashScenario.RecordStateAsync(share, retired));
            Assert.Equal(merged ? 1L : 0L, await CountAsync(share, $"SELECT count(*) FROM record_merges WHERE retired_id = '{retired}'"));
            Assert.Equal(2, await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT revision FROM records WHERE id = '{(merged ? survivor : edited)}'"));
        }

        // Two merges of the same pair in opposite directions, and a new link to the retired record racing the merge.
        var first = await PreviewAsync(moderator, ids["e"], ids["f"]);
        var second = await PreviewAsync(world.Admin, ids["f"], ids["e"]);
        var linkDraft = await world.Carla.CreateDraftAsync(M2Scenario.Create("v", "video", new { title = "Rook's gambit", credits = new[] { new { personId = ids["f"], role = "Actor" } } }));
        var linkPreview = await world.Carla.PreviewAsync(linkDraft);
        var races = await Task.WhenAll(
            StatusOf(TryMergeAsync(moderator, first)),
            StatusOf(TryMergeAsync(world.Admin, second)),
            StatusOf(world.Carla.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{linkDraft.Id}/submit",
                new { version = linkDraft.Version, previewToken = linkPreview.PreviewToken })));
        Assert.Equal(1, races.Take(2).Count(s => s == HttpStatusCode.Created));
        Assert.All(races.Take(2).Where(s => s != HttpStatusCode.Created), s => Assert.Equal(HttpStatusCode.Conflict, s));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM record_merges WHERE retired_id IN ('{ids["e"]}', '{ids["f"]}')"));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM records WHERE id IN ('{ids["e"]}', '{ids["f"]}') AND state = 'retired'"));
        // No published link points to a retired record, whatever the order.
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_links l JOIN records r ON r.id = l.target_id WHERE r.state <> 'published'"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-18")]
    public async Task A_sole_administrator_merges_directly_with_a_reason_while_direct_publication_is_off()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "tag", new { name = "Lighthouses" }),
            M2Scenario.Create("b", "tag", new { name = "Light houses" }));
        await M2Scenario.SetSettingAsync(share, "contributions.direct_publication", "false");
        var submissions = await CountAsync(share, "SELECT count(*) FROM submissions");

        // Catalog edits now need another reviewer, but the merge is a moderation action and applies directly.
        Assert.Equal("submit_for_review", (await admin.PreviewAsync(await admin.CreateDraftAsync(M2Scenario.Edit(ids["a"], "tag", 1, new { name = "Lighthouse" })))).Outcome);
        var result = await MergeAsync(admin, ids["a"], ids["b"], reason: "Two spellings of one tag.");
        Assert.Equal(ids["a"], result["survivorId"]!.GetValue<string>());
        Assert.Equal(submissions, await CountAsync(share, "SELECT count(*) FROM submissions"));
        Assert.Equal("retired", await HashScenario.RecordStateAsync(share, ids["b"]));
        var entry = Assert.Single((await admin.AuditAsync("moderation.duplicates_merged")).Items);
        Assert.Equal(("founder", "Two spellings of one tag."), (entry.Actor!.Username, entry.Details!["reason"]!.GetValue<string>()));
    }
    [Fact]
    [Trait("Case", "M3-13")]
    public async Task Conflicting_external_ids_need_a_choice_release_the_unchosen_claim_and_chained_merges_resolve_in_one_lookup()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Iron bridge", externalId1 = "tt0200001" }),
            M2Scenario.Create("b", "video", new { title = "The iron bridge", externalId1 = "tt0200002" }),
            M2Scenario.Create("c", "video", new { title = "Iron bridge (1938)" }));
        var (a, b, c) = (ids["a"], ids["b"], ids["c"]);

        // Two different values in one external ID slot need a choice before a token is given.
        var open = await PreviewAsync(world.Admin, a, b);
        Assert.Null(open["previewToken"]);
        Assert.Contains("choices.fields.externalId1", open["unresolved"]!.AsArray().Select(u => u!["field"]!.GetValue<string>()));
        var choices = new { fields = new { externalId1 = "retired" } };
        await MergeAsync(world.Admin, a, b, choices);

        // The survivor holds the chosen ID with its claim; the unchosen one is free again and the retired record holds none.
        Assert.Equal("tt0200002", (await world.Reader.RecordAsync(a))["externalId1"]!.GetValue<string>());
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{a}' AND external_id = 'tt0200002'"));
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, "external_id = 'tt0200001'"));
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{b}'"));
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("n", "video", new { title = "Stone arch", externalId1 = "tt0200001" }));
        Assert.DoesNotContain((await world.Carla.PreviewAsync(draft)).Errors, e => e.Code is "external_id_taken" or "external_id_pending");

        // The survivor is merged again: the first retired ID resolves to the final survivor in one lookup.
        await MergeAsync(world.Admin, c, a, new { fields = new { title = "survivor", externalId1 = "retired" } });
        var resolved = await world.Reader.GetAsync<JsonObject>($"/api/web/records/{b}");
        Assert.Equal((c, b), (resolved["id"]!.GetValue<string>(), resolved["resolvedFrom"]!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-12")]
    [Trait("Case", "M3-13")]
    public async Task Merge_details_expire_after_30_days_while_the_merge_entry_and_the_redirect_stay()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "tag", new { name = "Lighthouses" }),
            M2Scenario.Create("b", "tag", new { name = "Light houses" }));
        await MergeAsync(world.Admin, ids["a"], ids["b"]);
        const string Details = "SELECT (details IS NOT NULL)::text || '|' || (details_expired_at IS NOT NULL)::text FROM record_merges";
        Assert.Equal("true|false", await DatabaseSnapshot.ScalarAsync<string>(share.Database, Details));

        await share.AdvanceAsync(TimeSpan.FromDays(29), world.Admin, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("true|false", await DatabaseSnapshot.ScalarAsync<string>(share.Database, Details));

        await share.AdvanceAsync(TimeSpan.FromDays(2), world.Admin, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("false|true", await DatabaseSnapshot.ScalarAsync<string>(share.Database, Details));
        var merge = Assert.Single((await world.Admin.GetAsync<JsonObject>($"/api/web/records/{ids["a"]}/history"))["merges"]!.AsArray());
        Assert.Contains(ids["b"], merge!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(ids["a"], (await world.Reader.GetAsync<JsonObject>($"/api/web/records/{ids["b"]}"))["id"]!.GetValue<string>());
    }
}
