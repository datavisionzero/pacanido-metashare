using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// External ID claims across the archive (M3-02, M3-18) through the real endpoints: archived corrections replace or
/// remove an archived record's external ID directly with a reason, move its claim, respect record locks, and leave the
/// archival and the OSHash reservations as they were; two corrections racing for one ID never both win; and archive
/// retention releases a deleted record's claims exactly once, so another record can take the ID.
/// </summary>
public sealed class M3ArchivedCorrectionTests(PostgresFixture postgres)
{
    private static async Task<M2World> FilmShareAsync(TestShare share)
    {
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        return world;
    }

    private static Task<long> CountAsync(TestShare share, string sql) => ArchiveScenario.CountAsync(share, sql);

    private static async Task<PreviewDto> PreviewNewVideoAsync(MemberClient member, string externalId) =>
        await member.PreviewAsync(await member.CreateDraftAsync(M2Scenario.Create("new", "video", new { title = $"Film {externalId}", externalId1 = externalId })));

    [Fact]
    [Trait("Case", "M3-18")]
    [Trait("Case", "M3-02")]
    public async Task An_archived_external_id_is_corrected_directly_with_its_claim_while_the_archival_and_reservations_stay()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "North shore", externalId1 = "tt0000101" }),
            M2Scenario.Create("w", "video", new { title = "South shore", externalId1 = "tt0000202" }),
            M2Scenario.Create("p", "person", new { name = "Nils Berg", customString1 = "Nils B." }));
        var (v, w, p) = (ids["v"], ids["w"], ids["p"]);
        var hash = HashScenario.Hash(510);
        var versionId = await world.Carla.AddVersionAsync(v, hash);
        await world.Cleo.ConfirmAsync(v, versionId);
        await moderator.ArchiveAsync(v, "Archived while the print is checked.");
        await moderator.ArchiveAsync(p, "Archived as a duplicate.");
        var archival = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT id || '|' || archived_at || '|' || reason || '|' || cause FROM record_archivals WHERE record_id = '{v}'");

        // The correction screen shows the profile values with their source and what can be done with them.
        var view = await moderator.GetAsync<JsonObject>($"/api/web/moderation/records/{v}/archived-correction");
        var field = view["fields"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "externalId1")!;
        Assert.Equal(("imdb", "tt0000101", "set_or_remove"), (field["system"]!.GetValue<string>(), field["value"]!.GetValue<string>(), field["correction"]!.GetValue<string>()));
        Assert.Equal((1, false), (view["revision"]!.GetValue<int>(), view["locked"]!.GetValue<bool>()));
        await world.Carla.FailAsync(HttpMethod.Get, $"/api/web/moderation/records/{v}/archived-correction", null, HttpStatusCode.Forbidden);
        Assert.Equal("record_not_found", (await moderator.FailAsync(HttpMethod.Get, $"/api/web/moderation/records/{w}/archived-correction", null, HttpStatusCode.NotFound)).Code);

        // Refusals change nothing: a missing reason, a stale revision, a field that is not a profile value, a profile
        // value other than an external ID set to a new value, a blank ID, and an ID another record holds.
        Assert.Equal("reason", Assert.Single((await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(v, 1, new JsonObject { ["externalId1"] = "tt0000303" }, reason: " "),
            HttpStatusCode.UnprocessableEntity)).Fields!).Field);
        Assert.Equal("record_changed", (await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(v, 2, new JsonObject { ["externalId1"] = "tt0000303" }), HttpStatusCode.Conflict)).Code);
        Assert.Equal(("fields.title", "field_not_correctable"), Single(await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(v, 1, new JsonObject { ["title"] = "Other" }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(("fields.customString1", "removal_only"), Single(await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(p, 1, new JsonObject { ["customString1"] = "Other" }), HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(("fields.externalId1", "blank_external_id"), Single(await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(v, 1, new JsonObject { ["externalId1"] = "  " }), HttpStatusCode.UnprocessableEntity)));
        var taken = await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(v, 1, new JsonObject { ["externalId1"] = "tt0000202" }), HttpStatusCode.Conflict);
        Assert.Equal("external_id_taken", taken.Code);
        Assert.Contains(w, taken.Message, StringComparison.Ordinal);
        Assert.Equal(("record", w, "South shore"), (taken.Details!["holder"].GetProperty("kind").GetString(), taken.Details["holder"].GetProperty("recordId").GetString(),
            taken.Details["holder"].GetProperty("name").GetString()));
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM audit_log WHERE action LIKE 'moderation.archived_%'"));

        // An open reactivation request holds the record: the correction respects the lock until it is withdrawn.
        var reactivation = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(v, "video", 1));
        Assert.True((await moderator.GetAsync<JsonObject>($"/api/web/moderation/records/{v}/archived-correction"))["locked"]!.GetValue<bool>());
        Assert.Equal("records_locked", (await ArchiveScenario.ExpectAsync(moderator.TryCorrectArchivedAsync(v, 1, new JsonObject { ["externalId1"] = "tt0000303" }), HttpStatusCode.Conflict)).Code);
        await world.Carla.WithdrawAsync(reactivation);

        // The correction applies at once: a new archived revision, the claim moves, the old ID is free again.
        var result = await moderator.CorrectArchivedAsync(v, 1, new JsonObject { ["externalId1"] = "tt0000303" }, "The IMDb ID had a typo.");
        Assert.Equal((2, "externalId1"), (result["revision"]!.GetValue<int>(), Assert.Single(result["changed"]!.AsArray())!.GetValue<string>()));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, v));
        Assert.Equal(v, await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT record_id FROM record_external_ids WHERE external_id = 'tt0000303'"));
        Assert.Empty((await PreviewNewVideoAsync(world.Carla, "tt0000101")).Errors);
        var held = Assert.Single((await PreviewNewVideoAsync(world.Carla, "tt0000303")).Errors);
        Assert.Equal("external_id_taken", held.Code);
        Assert.Contains("archived", held.Message, StringComparison.Ordinal);

        // The archival, its reason, and the reserved match with its confirmation are untouched; the hash stays invisible.
        Assert.Equal(archival, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT id || '|' || archived_at || '|' || reason || '|' || cause FROM record_archivals WHERE record_id = '{v}' AND ended_at IS NULL"));
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        Assert.Equal((v, 1L), (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE id = {association}"),
            await HashScenario.CountedConfirmationsAsync(share, association)));
        Assert.False(await HashScenario.ResolvesAsync(api, hash));

        // History records the correction for reviewers; the audit entry has the reason.
        var history = await moderator.GetAsync<JsonObject>($"/api/web/records/{v}/history");
        Assert.Equal((2, "mona"), (history["entries"]![0]!["revision"]!.GetValue<int>(), history["entries"]![0]!["author"]!["username"]!.GetValue<string>()));
        Assert.Equal("tt0000101", (await moderator.GetAsync<JsonObject>($"/api/web/records/{v}/history/1"))["document"]!["externalId1"]!.GetValue<string>());
        Assert.Equal($"The IMDb ID had a typo.|{moderator.Id()}", await ArchiveScenario.AuditedAsync(share, "moderation.archived_external_id_corrected", v));

        // Removing an obsolete profile value is the same direct action under its own name.
        await moderator.CorrectArchivedAsync(p, 1, new JsonObject { ["customString1"] = null }, "The stage name field is no longer used.");
        Assert.Equal($"The stage name field is no longer used.|{moderator.Id()}", await ArchiveScenario.AuditedAsync(share, "moderation.archived_profile_values_removed", p));
        Assert.Null((await moderator.ArchiveDetailAsync(p))["document"]!["customString1"]);

        // Reactivation republishes the corrected record with the corrected claim.
        await moderator.ReactivateAsync(v, "The print checks out.");
        Assert.Equal("tt0000303", (await world.Reader.RecordAsync(v))["externalId1"]!.GetValue<string>());
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{v}'"));
        Assert.True(await HashScenario.ResolvesAsync(api, hash));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task Two_corrections_racing_for_one_external_id_never_both_win()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        string[] words = ["Amber", "Basalt", "Cobalt", "Driftwood", "Ember", "Fjord", "Granite", "Heather", "Indigo", "Juniper"];
        for (var round = 0; round < 5; round++)
        {
            var ids = await world.Admin.PublishDirectlyAsync(
                M2Scenario.Create("x", "video", new { title = words[2 * round] }, "A different film."),
                M2Scenario.Create("y", "video", new { title = words[2 * round + 1] }, "A different film."));
            await world.Admin.ArchiveAsync(ids["x"]);
            await world.Admin.ArchiveAsync(ids["y"]);
            var id = $"tt09{round:D5}";
            var outcomes = await Task.WhenAll(
                StatusOf(world.Admin.TryCorrectArchivedAsync(ids["x"], 1, new JsonObject { ["externalId1"] = id })),
                StatusOf(moderator.TryCorrectArchivedAsync(ids["y"], 1, new JsonObject { ["externalId1"] = id })));
            Assert.Equal(1, outcomes.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(1, outcomes.Count(s => s == HttpStatusCode.Conflict));
            Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"external_id = '{id}'"));
            var winner = outcomes[0] == HttpStatusCode.OK ? ids["x"] : ids["y"];
            var loser = winner == ids["x"] ? ids["y"] : ids["x"];
            Assert.Equal((winner, 2, 1), (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT record_id FROM record_external_ids WHERE external_id = '{id}'"),
                await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT revision FROM records WHERE id = '{winner}'"),
                await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT revision FROM records WHERE id = '{loser}'")));
        }
        Assert.Equal(5L, await CountAsync(share, "SELECT count(*) FROM audit_log WHERE action = 'moderation.archived_external_id_corrected'"));
    }

    [Fact]
    [Trait("Case", "M3-02")]
    public async Task Retention_deletion_releases_the_claims_of_the_deleted_record_exactly_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await FilmShareAsync(share);
        await world.Admin.SetRetentionDaysAsync(30);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Ada Brook", externalId1 = "nm0000501", externalId2 = "Q501" }),
            M2Scenario.Create("v", "video", new { title = "Lake ferry", externalId1 = "tt0000501" }));
        await world.Admin.ArchiveAsync(ids["p"]);
        await world.Admin.ArchiveAsync(ids["v"]);

        // While archived, the IDs stay held; on day 29 nothing changes.
        await share.AdvanceAsync(TimeSpan.FromDays(29), world.Admin, world.Carla, world.Cleo);
        await share.RunDueActionsAsync();
        Assert.Equal(3L, await ProfileScenario.ClaimCountAsync(share, $"record_id IN ('{ids["p"]}', '{ids["v"]}')"));
        Assert.Equal("external_id_taken", Assert.Single((await PreviewNewVideoAsync(world.Carla, "tt0000501")).Errors).Code);

        // After the deadline two competing workers delete both records once and release their claims once.
        await share.AdvanceAsync(TimeSpan.FromDays(2), world.Admin, world.Carla, world.Cleo);
        await Task.WhenAll(share.RunDueActionsAsync(), share.RunDueActionsAsync());
        Assert.Equal("deleted|deleted", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT string_agg(state, '|') FROM records WHERE id IN ('{ids["p"]}', '{ids["v"]}')"));
        Assert.Equal(0L, await ProfileScenario.ClaimCountAsync(share, $"record_id IN ('{ids["p"]}', '{ids["v"]}')"));
        Assert.Equal("1|2", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"""
            SELECT string_agg(details->>'releasedExternalIds', '|' ORDER BY (details->>'releasedExternalIds')) FROM audit_log WHERE action = 'archive.record_deleted'
            """));

        // The released IDs can be claimed again; a later run touches nobody's new claim.
        var claim = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("new", "person", new { name = "Ada Brooks", externalId1 = "nm0000501" }));
        Assert.Empty((await PreviewNewVideoAsync(world.Cleo, "tt0000501")).Errors);
        await share.AdvanceAsync(TimeSpan.FromDays(1), world.Admin, world.Carla, world.Cleo);
        await share.RunDueActionsAsync();
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"submission_id = '{claim}' AND external_id = 'nm0000501'"));
        Assert.Equal(2L, await CountAsync(share, "SELECT count(*) FROM audit_log WHERE action = 'archive.record_deleted'"));
        var person = (await world.Admin.ApproveAsync(claim, 1)).RecordIds!["new"];
        Assert.Equal(1L, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{person}' AND external_id = 'nm0000501'"));
    }

    private static (string Field, string Code) Single(ErrorDto error)
    {
        var field = Assert.Single(error.Fields!);
        return (field.Field, field.Code);
    }

    private static async Task<HttpStatusCode> StatusOf(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return response.StatusCode;
    }
}
