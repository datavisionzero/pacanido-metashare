using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.History;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-12 boundaries between restoration and the other M3 workflows: restoring an earlier revision changes only the
/// record's document. It never revives a removed match, lifts a block, undoes an archival, or takes back an external ID
/// another record now holds; links to merged records resolve to the survivor, and links to deleted records block it.
/// </summary>
public sealed class M3RestorationBoundaryTests(PostgresFixture postgres)
{
    private static string History(string id) => $"/api/web/records/{id}/history";

    private static Task<JsonObject> PreviewRestoreAsync(MemberClient member, string id, int revision) =>
        member.PostAsync<JsonObject>($"{History(id)}/{revision}/restore/preview", new { });

    private static Task<HttpResponseMessage> TryRestoreAsync(MemberClient member, string id, int revision, JsonObject preview) =>
        member.SendAsync(HttpMethod.Post, $"{History(id)}/{revision}/restore", new
        {
            currentRevision = preview["currentRevision"]!.GetValue<int>(),
            previewToken = preview["previewToken"]?.GetValue<string>(),
        });

    private static Task<long> CountAsync(TestShare share, string sql) => ArchiveScenario.CountAsync(share, sql);

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task Restoring_an_earlier_revision_neither_revives_a_removed_match_nor_lifts_a_block()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Quarry pond" })))["a"];

        // After revision 1: one version is confirmed, one removed as a wrong match, and one hash blocked.
        var (kept, removed, blocked) = (HashScenario.Hash(71), HashScenario.Hash(72), HashScenario.Hash(73));
        var keptVersion = await world.Carla.AddVersionAsync(id, kept, "Broadcast");
        await world.Cleo.ConfirmAsync(id, keptVersion);
        var removedVersion = await world.Carla.AddVersionAsync(id, removed);
        await world.Cleo.ReportAsync(id, removedVersion, "This file is a different film.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, removed),
            new { decision = "remove", reason = "Wrong film.", expectArchival = false });
        var blockedVersion = await world.Carla.AddVersionAsync(id, blocked);
        await world.Cleo.ReportAsync(id, blockedVersion, "Known collision.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blocked),
            new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "video", 1, new { title = "Quarry pond at night" }));

        const string evidence = """
            SELECT (SELECT string_agg(state, ',' ORDER BY id) FROM hash_associations) || '|' || (SELECT count(*) FROM hash_confirmations WHERE removed_at IS NULL)
              || '|' || (SELECT count(*) FROM hash_blocks WHERE lifted_at IS NULL) || '|' || (SELECT string_agg(status, ',' ORDER BY created_at) FROM hash_reports)
            """;
        var before = await DatabaseSnapshot.ScalarAsync<string>(share.Database, evidence);
        var preview = await PreviewRestoreAsync(world.Admin, id, 1);
        Assert.Empty(preview["obstacles"]!.AsArray());
        Assert.Equal("published", (await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await TryRestoreAsync(world.Admin, id, 1, preview))).Outcome);

        Assert.Equal(before, await DatabaseSnapshot.ScalarAsync<string>(share.Database, evidence));
        Assert.Equal((true, false, false), (await HashScenario.ResolvesAsync(api, kept), await HashScenario.ResolvesAsync(api, removed), await HashScenario.ResolvesAsync(api, blocked)));
        var record = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{id}");
        Assert.Equal((3, "Quarry pond"), (record.Revision, record.Document["title"]!.GetValue<string>()));
        Assert.Equal(keptVersion, Assert.Single(record.Versions!).Id);
        Assert.Equal(HttpStatusCode.Conflict, (await world.Carla.AddVersionAsync(id, new { oshash = blocked })).Status);
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task An_archived_record_is_not_restored_and_a_restoration_never_takes_back_an_external_id_another_record_holds()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "person", new { name = "Ada Brook", externalId1 = "nm0000601" }),
            M2Scenario.Create("x", "person", new { name = "Wim Oaks" }));
        var (a, x) = (ids["a"], ids["x"]);

        // Ada's IMDb ID is corrected; the old one is then assigned to another person.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(a, "person", 1, new { name = "Ada Brook", externalId1 = "nm0000602" }));
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(x, "person", 1, new { name = "Wim Oaks", externalId1 = "nm0000601" }));

        // Restoring Ada's first revision would take the ID back: the preview names the holder and issues no token.
        var preview = await PreviewRestoreAsync(world.Admin, a, 1);
        var issue = Assert.Single(preview["proposal"]!["errors"]!.AsArray())!;
        Assert.Equal(("external_id_taken", "externalId1"), (issue["code"]!.GetValue<string>(), issue["field"]!.GetValue<string>()));
        Assert.Contains(x, issue["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(preview["previewToken"]);
        Assert.Equal("preview_outdated", (await MemberClient.ReadError(await TryRestoreAsync(world.Admin, a, 1, preview), HttpStatusCode.Conflict)).Code);
        Assert.Equal(("nm0000602", "nm0000601"), ((await world.Reader.RecordAsync(a))["externalId1"]!.GetValue<string>(), (await world.Reader.RecordAsync(x))["externalId1"]!.GetValue<string>()));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM record_external_ids WHERE external_id = 'nm0000601' AND record_id = '{x}'"));

        // An archived record returns only through reactivation; restoring one of its revisions is refused.
        await world.Admin.ArchiveAsync(a, "Duplicate entry under review.");
        Assert.Equal("record_not_published", (await world.Admin.FailAsync(HttpMethod.Post, $"{History(a)}/1/restore/preview", new { }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("record_not_published", (await MemberClient.ReadError(await TryRestoreAsync(world.Admin, a, 1, preview), HttpStatusCode.Conflict)).Code);
        Assert.Equal(("archived", 1L), (await HashScenario.RecordStateAsync(share, a),
            await CountAsync(share, $"SELECT count(*) FROM record_archivals WHERE record_id = '{a}' AND ended_at IS NULL")));
    }

    [Fact]
    [Trait("Case", "M3-11")]
    [Trait("Case", "M3-12")]
    public async Task A_restored_link_to_a_merged_record_resolves_to_the_survivor_and_a_link_to_a_deleted_record_blocks_restoration()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("t1", "tag", new { name = "Lighthouses" }),
            M2Scenario.Create("t2", "tag", new { name = "Beacons" }),
            M2Scenario.Create("s", "studio", new { name = "Brief Pictures" }),
            M2Scenario.Create("v", "video", new { title = "Beacon", tagIds = new[] { "t1", "t2" } }),
            M2Scenario.Create("w", "video", new { title = "Shore watch", studioIds = new[] { "s" } }));
        var (t1, t2, studio, v, w) = (ids["t1"], ids["t2"], ids["s"], ids["v"], ids["w"]);
        await world.Admin.PublishDirectlyAsync(
            M2Scenario.Edit(v, "video", 1, new { title = "Beacon (1998)" }),
            M2Scenario.Edit(w, "video", 1, new { title = "Shore watch (1998)" }));

        // The retired tag resolves to the survivor and the duplicate link collapses.
        var merge = await world.Admin.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = t1, retiredId = t2 });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await world.Admin.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = t1,
            retiredId = t2,
            reason = "Same tag twice.",
            previewToken = merge["previewToken"]!.GetValue<string>(),
        }));
        var preview = await PreviewRestoreAsync(world.Admin, v, 1);
        Assert.Empty(preview["obstacles"]!.AsArray());
        var substitution = Assert.Single(preview["substitutions"]!.AsArray())!;
        Assert.Equal(("tagIds[1]", t2, t1), (substitution["field"]!.GetValue<string>(), substitution["from"]!.GetValue<string>(), substitution["to"]!.GetValue<string>()));
        Assert.Equal("published", (await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await TryRestoreAsync(world.Admin, v, 1, preview))).Outcome);
        Assert.Equal($"[\"{t1}\"]", (await world.Reader.RecordAsync(v))["tagIds"]!.ToJsonString());

        // The studio is archived and deleted by retention; restoring w's first revision is blocked and names it.
        await world.Admin.SetRetentionDaysAsync(1);
        await world.Admin.ArchiveAsync(studio, "The studio entry was a placeholder.");
        await share.AdvanceAsync(TimeSpan.FromDays(2), world.Admin, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, studio));
        var blocked = await PreviewRestoreAsync(world.Admin, w, 1);
        var obstacle = Assert.Single(blocked["obstacles"]!.AsArray())!;
        Assert.Equal((RestorationService.ReferenceUnavailable, studio, "studioIds[0]"),
            (obstacle["code"]!.GetValue<string>(), obstacle["recordId"]!.GetValue<string>(), obstacle["field"]!.GetValue<string>()));
        Assert.Equal(RestorationService.Blocked, (await MemberClient.ReadError(await TryRestoreAsync(world.Admin, w, 1, blocked), HttpStatusCode.Conflict)).Code);
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_links l JOIN records r ON r.id = l.target_id WHERE r.state IN ('retired', 'deleted')"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }
}
