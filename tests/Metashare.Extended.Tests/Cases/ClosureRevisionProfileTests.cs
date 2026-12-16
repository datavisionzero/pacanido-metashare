using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data.Migrations;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Historical revisions keep their profile context during restoration (vision 156: "never interpret a value under a
/// different profile solely because the slot number matches"). A revision records the profile it was written under. A
/// restoration under another profile, or of an older revision whose profile is unknown, exposes each profile value for
/// explicit correction instead of publishing it under the new mapping.
/// </summary>
public sealed class ClosureRevisionProfileTests(PostgresFixture postgres)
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

    private static List<(string Code, string? Field)> Obstacles(JsonObject preview) =>
        [.. preview["obstacles"]!.AsArray().Select(o => (o!["code"]!.GetValue<string>(), o["field"]?.GetValue<string>()))];

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task A_revision_written_under_another_profile_is_not_restored_under_the_new_mapping()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;

        // Profile A maps people.externalId1 to IMDb. Revision 1 of Ada holds an IMDb ID.
        var a = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        var ada = (await admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Ada Example", externalId1 = "nm0000001", handle = "ada" })))["p"];
        Assert.Equal(a, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT profile_id FROM record_revisions WHERE record_id = '{ada}' AND revision = 1"));

        // The dependency is resolved explicitly, and the share switches to profile B, which maps the same slot to TMDb.
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ada, "person", 1, new { name = "Ada Example", handle = "ada" }));
        var next = ProfileScenario.FilmDefinition();
        next["externalIds"]!["people.externalId1"] = "tmdb";
        var b = (await admin.PublishProfileAsync(next, "customize", "Film catalog with TMDb"))["id"]!.GetValue<string>();
        Assert.NotEqual(a, b);

        // Restoring revision 1 would publish the IMDb ID as a TMDb ID; the preview exposes it for explicit correction.
        var preview = await PreviewRestoreAsync(admin, ada, 1);
        Assert.Equal([("profile_context_changed", "externalId1")], Obstacles(preview));
        Assert.Contains(a, preview["obstacles"]![0]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(preview["previewToken"]);
        using (var refused = await TryRestoreAsync(admin, ada, 1, preview))
        {
            var error = await MemberClient.ReadError(refused, HttpStatusCode.Conflict);
            Assert.Equal("restoration_blocked", error.Code);
        }
        Assert.Null((await world.Reader.RecordAsync(ada))["externalId1"]);
        Assert.Equal(2, (await admin.JsonAsync($"/api/web/records/{ada}"))["revision"]!.GetValue<int>());

        // Revision 2 holds no profile values and restores normally; new revisions record profile B.
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ada, "person", 2, new { name = "Ada Example", handle = "ada.example" }));
        var clean = await PreviewRestoreAsync(admin, ada, 2);
        Assert.Empty(Obstacles(clean));
        Assert.Equal("published", (await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await TryRestoreAsync(admin, ada, 2, clean))).Outcome);
        Assert.Equal(b, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT profile_id FROM record_revisions WHERE record_id = '{ada}' AND revision = 4"));
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task An_older_revision_with_an_unknown_profile_exposes_its_profile_values_and_a_known_one_restores()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var ada = (await admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Ada Example", externalId1 = "nm0000001" })))["p"];
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ada, "person", 1, new { name = "Ada Example", externalId1 = "nm0000002" }));

        // Revision 1 of the same profile restores; the same revision without a recorded profile does not.
        Assert.Empty(Obstacles(await PreviewRestoreAsync(admin, ada, 1)));
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE record_revisions SET profile_id = NULL WHERE record_id = '{ada}' AND revision = 1");
        var preview = await PreviewRestoreAsync(admin, ada, 1);
        Assert.Equal([("profile_context_changed", "externalId1")], Obstacles(preview));
        Assert.Contains("was not recorded", preview["obstacles"]![0]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M3-12")]
    public async Task The_migration_records_the_active_profile_only_for_revisions_published_since_the_last_switch()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var before = (await admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Ada Example" })))["p"];
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var custom = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        share.Clock.Advance(TimeSpan.FromMinutes(5));
        var after = (await admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Grace Hopper" })))["p"];

        // The backfill statement of the migration, run on the state an earlier version left: no recorded contexts.
        var script = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly).Single(s => s.Name == "202612153101_revision_profile_context.sql");
        var backfill = script.Sql[script.Sql.IndexOf("UPDATE record_revisions rv", StringComparison.Ordinal)..];
        await M2Scenario.ExecuteAsync(share.Database, $"BEGIN; UPDATE record_revisions SET profile_id = NULL, profile_revision = NULL; {backfill} COMMIT;");
        Assert.Null(await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT profile_id FROM record_revisions WHERE record_id = '{before}'"));
        Assert.Equal(custom, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT profile_id FROM record_revisions WHERE record_id = '{after}'"));
    }
}
