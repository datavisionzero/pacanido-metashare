using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Client;

/// <summary>
/// M4-11 with the real pinned pacanido client (0.1.0-rc.29, commit daa6dab): profile files exported from Metashare's
/// profile editor on fresh installations, Remote Lookup into libraries on a matching or a different profile, and
/// standalone studio owners and category parents without a synchronized copy. Run with
/// <c>scripts/extended-tests.sh client</c>. Evidence: docs/verification/M4.md (Client observations).
/// </summary>
[Trait("Suite", "client")]
[Collection(ClientCollection.Name)]
public sealed class M4ClientProfileTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private const string ProfileExport = "/api/web/profile/export";

    [Fact]
    [Trait("Case", "M4-11")]
    public async Task An_exported_custom_profile_at_revision_3_installs_fresh_or_by_upgrades_and_its_documents_import()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        var admin = client.Admin;

        // Three publisher revisions of one custom profile from the profile editor, each exported as members download it.
        var definition = ProfileScenario.FilmDefinition();
        var first = await admin.PublishProfileAsync(definition, name: "Film archive");
        var profileId = first["id"]!.GetValue<string>();
        var exports = new List<JsonObject> { await ExportAsync(admin) };
        definition = definition.DeepClone().AsObject();
        definition["codes"]!["people.genderId"]!["3"] = new JsonObject { ["meaning"] = "Nonbinary" };
        await admin.PublishProfileAsync(definition);
        exports.Add(await ExportAsync(admin));
        definition = definition.DeepClone().AsObject();
        definition["externalIds"]!["studios.externalId1"] = "wikidata";
        await admin.PublishProfileAsync(definition);
        var (_, key) = await client.ReaderKeyAsync();
        using var server = new ContributionClient(client.Share, key);
        var download = (await server.GetAsync("profile/export")).Expect(HttpStatusCode.OK).Json;
        Assert.True(JsonNode.DeepEquals(await ExportAsync(admin), download));
        exports.Add(download);
        Assert.Equal([1, 2, 3], exports.Select(e => e["publisherRevision"]!.GetValue<int>()));
        Assert.All(exports, e => Assert.Equal(profileId, e["id"]!.GetValue<string>()));

        // The catalog uses the profile's external IDs and codes; one video has a title and nothing else.
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("founder", "person", new { name = "Studio founder" }),
            M2Scenario.Create("ada", "person", new { name = "Ada Archivist", externalId1 = "nm0000001", genderId = 3 }),
            M2Scenario.Create("studio", "studio", new { name = "Signal works", ownerPersonId = "founder", externalId1 = "Q100" }),
            M2Scenario.Create("films", "category", new { name = "Films" }),
            M2Scenario.Create("shorts", "category", new { name = "Short films", parentId = "films" }),
            M2Scenario.Create("engines", "video", new
            {
                title = "Engines",
                externalId1 = "tt0000001",
                publishedOn = "2026-02-28",
                studioIds = new[] { "studio" },
                categoryIds = new[] { "shorts" },
                credits = new[] { new { personId = "ada", role = "Director" } },
            }),
            M2Scenario.Create("looms", "video", new { title = "Looms" }));
        using (var api = client.Share.NewApiClient(key))
        {
            var discovery = await ProfileScenario.CapabilitiesAsync(api);
            Assert.Equal([profileId], discovery["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));
            Assert.Equal(3, discovery["profileRevisions"]![profileId]!.GetValue<int>());
        }

        // A fresh installation that never saw revisions 1 and 2 imports revision 3 directly.
        await using (var fresh = await PacanidoInstance.StartAsync())
        {
            var hashes = await AddFilesAsync(fresh, client, ids);
            var installed = await fresh.ImportProfileAsync(exports[2]);
            Assert.Equal((1, 3, false), (installed["revision"]!.GetValue<int>(), installed["publisherRevision"]!.GetValue<int>(), installed["revised"]!.GetValue<bool>()));

            // A library on pacanido's Standard profile cannot use a share that serves only the custom profile.
            var standard = await fresh.AddLibraryAsync("standard");
            var refused = await fresh.AddSourceAsync(client, key, [standard], expect: HttpStatusCode.Conflict);
            output.WriteLine($"Standard library on the custom share: {refused}");
            Assert.Contains("does not support the profile org.pacanido.standard", refused["message"]!.GetValue<string>(), StringComparison.Ordinal);

            var library = await fresh.AddLibraryAsync("films", profileId);
            var source = (await fresh.AddSourceAsync(client, key, [library]))["id"]!.GetValue<string>();
            await AssertImportedAsync(fresh, client, library, source, hashes.Count, customProfile: true);
            var video = await fresh.VideoOfAsync(library, "engines.mp4");
            Assert.Equal(profileId, video["profile"]?["profileId"]?.GetValue<string>() ?? video["profile"]?["id"]?.GetValue<string>());
        }

        // Another fresh installation upgrades from revision 1 to 2 to 3, as each was exported.
        await using (var upgraded = await PacanidoInstance.StartAsync())
        {
            await AddFilesAsync(upgraded, client, ids: null);
            var library = (string?)null;
            for (var revision = 1; revision <= 3; revision++)
            {
                var result = await upgraded.ImportProfileAsync(exports[revision - 1]);
                Assert.Equal((revision, revision, revision > 1, true),
                    (result["revision"]!.GetValue<int>(), result["publisherRevision"]!.GetValue<int>(), result["revised"]!.GetValue<bool>(), result["changed"]!.GetValue<bool>()));
                library ??= await upgraded.AddLibraryAsync("films", profileId);
                if (revision < 3)
                {
                    // The share's minimum revision is checked when connecting: revision 3 is required.
                    var error = await upgraded.AddSourceAsync(client, key, [library], expect: HttpStatusCode.Conflict);
                    Assert.Contains("revision 3", error["message"]!.GetValue<string>(), StringComparison.Ordinal);
                    Assert.Contains($"revision {revision} is installed", error["message"]!.GetValue<string>(), StringComparison.Ordinal);
                }
            }
            // Loading an older export again is a rollback, the same revision with another definition a conflict.
            Assert.Equal("profile_rollback", (await upgraded.ImportProfileAsync(exports[1], HttpStatusCode.Conflict))["code"]!.GetValue<string>());
            Assert.False((await upgraded.ImportProfileAsync(exports[2]))["changed"]!.GetValue<bool>());
            var tampered = exports[2].DeepClone().AsObject();
            tampered["definition"]!["externalIds"]!["videos.externalId2"] = "wikidata";
            Assert.Equal("profile_revision_conflict", (await upgraded.ImportProfileAsync(tampered, HttpStatusCode.Conflict))["code"]!.GetValue<string>());

            var source = (await upgraded.AddSourceAsync(client, key, [library!]))["id"]!.GetValue<string>();
            await AssertImportedAsync(upgraded, client, library!, source, 2, customProfile: true);
        }
    }

    [Fact]
    [Trait("Case", "M4-11")]
    public async Task A_library_on_another_profile_imports_standard_fields_and_standalone_owners_and_parents_resolve_only_in_documents()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        var admin = client.Admin;
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("founder", "person", new { name = "Studio founder" }),
            M2Scenario.Create("ada", "person", new { name = "Ada Archivist" }),
            M2Scenario.Create("studio", "studio", new { name = "Signal works", ownerPersonId = "founder" }),
            M2Scenario.Create("plain", "studio", new { name = "Relay works" }),
            M2Scenario.Create("films", "category", new { name = "Films" }),
            M2Scenario.Create("shorts", "category", new { name = "Short films", parentId = "films" }),
            M2Scenario.Create("engines", "video", new
            {
                title = "Engines",
                description = "A study of engines.",
                publishedOn = "2026-02-28",
                studioIds = new[] { "studio" },
                categoryIds = new[] { "shorts" },
                credits = new[] { new { personId = "ada", role = "Director" } },
            }),
            M2Scenario.Create("looms", "video", new { title = "Looms" }));
        var (_, key) = await client.ReaderKeyAsync();
        using var api = client.Share.NewApiClient(key);
        Assert.Equal(["*"], (await ProfileScenario.CapabilitiesAsync(api))["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));

        await using var pacanido = await PacanidoInstance.StartAsync();
        // The library uses a profile of its own that the share does not know.
        var own = new JsonObject
        {
            ["id"] = "org.example.home",
            ["name"] = "Home collection",
            ["publisherRevision"] = 1,
            ["definition"] = new JsonObject
            {
                ["labels"] = new JsonObject { ["videos.title"] = "Title" },
                ["externalIds"] = new JsonObject { ["people.externalId1"] = "Home register" },
            },
        };
        await pacanido.ImportProfileAsync(own);
        var browse = await pacanido.AddLibraryAsync("browse", "org.example.home");

        // Standalone live results in a library without any local or synchronized copy.
        var source = (await pacanido.AddSourceAsync(client, key, [browse]))["id"]!.GetValue<string>();
        var live = $"admin/libraries/{browse}/references/{source}?live=true";
        var founder = await pacanido.CallAsync(HttpMethod.Post, live, new { collection = "people", query = "Studio founder" });
        Assert.Equal(ids["founder"], Assert.Single(founder!["items"]!.AsArray())!["id"]!.GetValue<string>());
        var plain = await pacanido.CallAsync(HttpMethod.Post, live, new { collection = "studios", query = "Relay works" });
        Assert.Equal(ids["plain"], Assert.Single(plain!["items"]!.AsArray())!["id"]!.GetValue<string>());
        // By exact ID, because the name also finds the child category, whose parent fails the whole page (below).
        var top = await pacanido.CallAsync(HttpMethod.Post, live, new { collection = "categories", query = ids["films"] });
        Assert.Equal(ids["films"], Assert.Single(top!["items"]!.AsArray())!["id"]!.GetValue<string>());
        // Client limitation at 0.1.0-rc.29: a studio with an owner and a category with a parent fail the whole live
        // request, because pacanido resolves them only inside a video document or a synchronized copy and never asks the
        // share for the related record by its exact ID.
        foreach (var (collection, query) in new[] { ("studios", "Signal works"), ("categories", "Short films") })
        {
            var (status, body) = await pacanido.SendAsync(HttpMethod.Post, live, new { collection, query });
            output.WriteLine($"Live {collection} result with an owner or parent: HTTP {(int)status} {body}");
            Assert.Equal(HttpStatusCode.BadGateway, status);
            Assert.Contains("incomplete record references", body, StringComparison.Ordinal);
        }
        // The share answers both, and the related record by exact ID, so a client can verify the reference.
        var studioPage = await SourceApi.SearchAsync(api, new { collection = "studios", query = "Signal works", limit = 10 });
        Assert.Equal(ids["founder"], studioPage.Items.Single()["ownerPersonId"]!.GetValue<string>());
        var ownerPage = await SourceApi.SearchAsync(api, new { collection = "people", query = ids["founder"], limit = 10 });
        Assert.Equal("Studio founder", ownerPage.Items.Single()["name"]!.GetValue<string>());
        var childPage = await SourceApi.SearchAsync(api, new { collection = "categories", query = "Short films", limit = 10 });
        Assert.Equal(ids["films"], childPage.Items.Single()["parentId"]!.GetValue<string>());

        // Remote Lookup into the library on the other profile imports the standard fields, owner and parent included.
        // Populate the directory before the library's initial scan, as in the custom profile case.
        var hashes = await AddFilesAsync(pacanido, client, ids);
        var library = await pacanido.AddLibraryAsync("films", "org.example.home");
        await pacanido.CallAsync(HttpMethod.Put, $"admin/plugins/{source}/libraries/{library}", new { enabled = true, matchMode = "remote" });
        await AssertImportedAsync(pacanido, client, library, source, hashes.Count, customProfile: false);
        var engines = await pacanido.VideoOfAsync(library, "engines.mp4");
        Assert.Equal("A study of engines.", engines["fields"]!["description"]!.GetValue<string>());
        Assert.DoesNotContain(engines["fields"]!.AsObject(), f => f.Key.StartsWith("externalId", StringComparison.Ordinal) || f.Key.StartsWith("custom", StringComparison.Ordinal));
    }

    private static async Task<JsonObject> ExportAsync(MemberClient admin)
    {
        var (status, _, file) = await admin.DownloadAsync(ProfileExport);
        Assert.Equal(HttpStatusCode.OK, status);
        return file!;
    }

    /// <summary>
    /// Two synthetic media files for Engines and Looms. The bytes are the same on every installation, so their OSHashes
    /// are too. With <paramref name="ids"/> the share learns them as versions of the two videos.
    /// </summary>
    private static async Task<Dictionary<string, string>> AddFilesAsync(PacanidoInstance pacanido, ClientShare client, Dictionary<string, string>? ids)
    {
        var hashes = new Dictionary<string, string>
        {
            ["engines"] = pacanido.AddMediaFile("films/engines.mp4", seed: 1101),
            ["looms"] = pacanido.AddMediaFile("films/looms.mp4", seed: 1102),
        };
        if (ids is not null)
        {
            foreach (var (reference, hash) in hashes)
            {
                await client.Admin.AddVersionAsync(ids[reference], hash);
            }
        }
        return hashes;
    }

    /// <summary>Lets pacanido match both files and checks what it imported.</summary>
    private static async Task AssertImportedAsync(PacanidoInstance pacanido, ClientShare client, string library, string source, int files, bool customProfile)
    {
        await pacanido.SettleAsync(files);
        var matches = await pacanido.WaitForMatchesAsync(source, files);
        Assert.All(matches.Values, m => Assert.True(m.State == "applied", $"{m.State}: {m.Error}"));
        Assert.Contains(client.Requests, r => r.IsLookup && r.Status == 200);

        var engines = await pacanido.VideoOfAsync(library, "engines.mp4");
        Assert.Equal("Engines", PacanidoAdmin.Title(engines));
        Assert.Equal("2026-02-28", engines["fields"]!["publishedOn"]!.GetValue<string>());
        Assert.Equal(["Ada Archivist (Director)"], PacanidoAdmin.Linked(engines, "people"));
        Assert.Equal(["Signal works"], PacanidoAdmin.Linked(engines, "studios"));
        Assert.Equal(["Short films"], PacanidoAdmin.Linked(engines, "categories"));
        var association = engines["associations"]!.AsArray();
        var studio = await pacanido.RecordAsync(library, "studios", association.Single(a => a!["kind"]!.GetValue<string>() == "studios")!["recordId"]!.GetValue<string>());
        Assert.Equal("Studio founder", studio["owner"]?["name"]?.GetValue<string>());
        var category = await pacanido.RecordAsync(library, "categories", association.Single(a => a!["kind"]!.GetValue<string>() == "categories")!["recordId"]!.GetValue<string>());
        Assert.Equal("Films", category["parent"]?["name"]?.GetValue<string>());
        var person = await pacanido.RecordAsync(library, "people", association.Single(a => a!["kind"]!.GetValue<string>() == "people")!["recordId"]!.GetValue<string>());
        if (customProfile)
        {
            Assert.Equal("tt0000001", engines["fields"]!["externalId1"]!.GetValue<string>());
            Assert.Equal("nm0000001", person["record"]!["externalId1"]!.GetValue<string>());
            Assert.Equal(3, person["record"]!["genderId"]!.GetValue<int>());
            Assert.Equal("Q100", studio["record"]!["externalId1"]!.GetValue<string>());
        }
        else
        {
            Assert.Null(person["record"]!["externalId1"]);
        }

        // The title-only catalog video imports as a title and nothing else.
        var looms = await pacanido.VideoOfAsync(library, "looms.mp4");
        Assert.Equal(["title"], looms["fields"]!.AsObject().Where(f => f.Value is not null).Select(f => f.Key));
        Assert.Empty(looms["associations"]!.AsArray());
    }
}
