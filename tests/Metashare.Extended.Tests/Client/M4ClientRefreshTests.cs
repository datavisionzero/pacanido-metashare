using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Client;

/// <summary>
/// M4-13 with the real pinned pacanido client (0.1.0-rc.29, commit daa6dab): after the share corrects credits of
/// imported videos, the share's current data is checked on its own, then what the client does with it: scheduled
/// rechecks, an explicit re-lookup (handover), a locally edited and locked video, an edit without a lock, an ambiguous
/// (probable) match, a missing match, a match reassigned to another video, and a merged person.
/// Run with <c>scripts/extended-tests.sh client</c>. Evidence: docs/verification/M4.md (Client observations).
/// </summary>
[Trait("Suite", "client")]
[Collection(ClientCollection.Name)]
public sealed class M4ClientRefreshTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private static readonly string[] Files = ["engines", "looms", "spindles", "gears", "bobbins"];

    [Fact]
    [Trait("Case", "M4-13")]
    public async Task Corrected_credits_reach_the_share_at_once_while_the_client_refreshes_only_on_request_and_protects_only_locked_videos()
    {
        await using var client = await ClientShare.StartAsync(postgres);
        var admin = client.Admin;
        var carla = await client.Share.AddMemberAsync(admin, "contributor", "carla");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("ada", "person", new { name = "Ada Archivist" }),
            M2Scenario.Create("ben", "person", new { name = "Ben Ernst" }),
            M2Scenario.Create("bdup", "person", new { name = "B. Ernst" }, explanation: "Credited under a short name."),
            M2Scenario.Create("cy", "person", new { name = "Cy Weaver" }),
            Video("engines", "Engines", ("ada", "Director")),
            Video("looms", "Looms", ("ada", "Director")),
            Video("spindles", "Spindles", ("bdup", "Actor")),
            Video("gears", "Gears", ("cy", "Director")),
            Video("bobbins", "Bobbins", ("cy", "Director")),
            Video("pulleys", "Pulleys", ("ben", "Director")));
        var (_, key) = await client.ReaderKeyAsync();
        using var api = client.Share.NewApiClient(key);

        await using var pacanido = await PacanidoInstance.StartAsync();
        var hashes = new Dictionary<string, string>();
        for (var i = 0; i < Files.Length; i++)
        {
            var name = Files[i];
            hashes[name] = pacanido.AddMediaFile($"films/{name}.mp4", seed: 1400 + i);
            // Bobbins' file was linked by a Contributor, so its confidence depends on the confirmation threshold.
            await (name == "bobbins" ? carla : admin).AddVersionAsync(ids[name], hashes[name]);
        }
        var library = await pacanido.AddLibraryAsync("films");
        var source = (await pacanido.AddSourceAsync(client, key, [library]))["id"]!.GetValue<string>();
        await pacanido.SettleAsync(Files.Length);
        var imported = await pacanido.WaitForMatchesAsync(source, Files.Length);
        Assert.All(imported.Values, m => Assert.Equal("applied", m.State));
        var local = new Dictionary<string, string>();
        foreach (var name in Files)
        {
            local[name] = (await pacanido.VideoOfAsync(library, name + ".mp4"))["id"]!.GetValue<string>();
        }
        Assert.Equal(["B. Ernst (Actor)"], PacanidoAdmin.Linked(await Local("spindles"), "people"));

        // The Reader edits two titles locally: Looms with the lock pacanido offers, Spindles without it.
        await EditTitleAsync(pacanido, library, local["looms"], "Looms (my cut)", locked: true);
        await EditTitleAsync(pacanido, library, local["spindles"], "Spindles (my cut)", locked: false);

        // The community corrects the share: new credits on Engines, Looms, and Bobbins; the short-name person is merged
        // into Ben Ernst; Gears is archived (its file becomes a miss); Bobbins' match becomes probable.
        await EditCreditsAsync(admin, ids, "engines", "Engines", ("ada", "Director"), ("ben", "Actor"));
        await EditCreditsAsync(admin, ids, "looms", "Looms", ("ada", "Director"), ("ben", "Actor"));
        await EditCreditsAsync(admin, ids, "bobbins", "Bobbins", ("cy", "Director"), ("ben", "Actor"));
        await MergeAsync(admin, survivor: ids["ben"], retired: ids["bdup"]);
        await admin.ArchiveAsync(ids["gears"], "Withdrawn by the community.");
        await admin.SetMinimumConfirmationsAsync(1);

        // Current server data, checked separately from any client: every lookup returns the corrected state at once.
        Assert.Equal(["Ada Archivist (Director)", "Ben Ernst (Actor)"], await CreditsAsync(api, hashes["engines"]));
        Assert.Equal(["Ada Archivist (Director)", "Ben Ernst (Actor)"], await CreditsAsync(api, hashes["looms"]));
        Assert.Equal(["Ben Ernst (Actor)"], await CreditsAsync(api, hashes["spindles"]));
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(api, hashes["bobbins"]));
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, hashes["gears"])).Status);

        // The client does not refresh on its own: a recheck covers only files without a match, so nothing is asked.
        var lookups = client.Requests.Count(r => r.IsLookup);
        await pacanido.CallAsync(HttpMethod.Patch, $"admin/plugins/{source}", new { recheckDays = 7 });
        Assert.Equal(0, (await pacanido.CallAsync(HttpMethod.Post, $"admin/plugins/{source}/recheck"))!["count"]!.GetValue<int>());
        await Task.Delay(TimeSpan.FromSeconds(10));
        Assert.Equal(lookups, client.Requests.Count(r => r.IsLookup));
        Assert.Equal(["Ada Archivist (Director)"], PacanidoAdmin.Linked(await Local("engines"), "people"));

        // An explicit re-lookup (handover) is refused for the locked video and asks the share for the others.
        var refused = await pacanido.CallAsync(HttpMethod.Post, $"admin/libraries/{library}/handover",
            new { plugin = source, videos = new[] { local["looms"] } }, HttpStatusCode.Conflict);
        Assert.Equal("video_locked", refused!["code"]!.GetValue<string>());
        var handed = new[] { "engines", "spindles", "gears", "bobbins" };
        await pacanido.CallAsync(HttpMethod.Post, $"admin/libraries/{library}/handover",
            new { plugin = source, videos = handed.Select(n => local[n]).ToArray() });
        var outcome = await pacanido.WaitForMatchesAsync(source, Files.Length);
        foreach (var name in Files)
        {
            var video = await Local(name);
            output.WriteLine($"{name}: {outcome[name + ".mp4"].State} {outcome[name + ".mp4"].Error} | title \"{PacanidoAdmin.Title(video)}\" | credits {string.Join(", ", PacanidoAdmin.Linked(video, "people"))} | locked {video["locked"]}");
        }

        // Untouched and eligible: Engines takes the corrected credits.
        Assert.Equal("applied", outcome["engines.mp4"].State);
        Assert.Equal(["Ada Archivist (Director)", "Ben Ernst (Actor)"], PacanidoAdmin.Linked(await Local("engines"), "people"));
        // Edited with a lock: Looms keeps the local title and the old credits, and no update notice exists.
        var looms = await Local("looms");
        Assert.Equal(("Looms (my cut)", true), (PacanidoAdmin.Title(looms), looms["locked"]!.GetValue<bool>()));
        Assert.Equal(["Ada Archivist (Director)"], PacanidoAdmin.Linked(looms, "people"));
        // Ambiguous (probable): Bobbins becomes a suggestion and stays unchanged until the administrator decides.
        Assert.Equal("suggested", outcome["bobbins.mp4"].State);
        Assert.Equal(["Cy Weaver (Director)"], PacanidoAdmin.Linked(await Local("bobbins"), "people"));
        // Missing: Gears is a miss now, and the local video keeps its metadata.
        Assert.Equal("none", outcome["gears.mp4"].State);
        var gears = await Local("gears");
        Assert.Equal(("Gears", local["gears"]), (PacanidoAdmin.Title(gears), gears["id"]!.GetValue<string>()));
        Assert.Equal(["Cy Weaver (Director)"], PacanidoAdmin.Linked(gears, "people"));
        // Client limitation: an edit without the lock is not protected, so Spindles loses its local title. The merged
        // person is not recognised: the survivor is linked by name as another record and the retired one stays.
        var spindles = await Local("spindles");
        Assert.Equal("applied", outcome["spindles.mp4"].State);
        Assert.Equal("Spindles", PacanidoAdmin.Title(spindles));
        Assert.Equal(["Ben Ernst (Actor)"], PacanidoAdmin.Linked(spindles, "people"));
        Assert.Contains(await pacanido.RecordsAsync(library, "people"), p => p!["name"]!.GetValue<string>() == "B. Ernst");

        // Reassigned: the share moves Gears' reserved file to Pulleys. A further re-lookup of the local Gears video
        // receives the document of another source video.
        await admin.TransferReservedAsync(await HashScenario.LiveAssociationAsync(client.Share, hashes["gears"]), ids["pulleys"], "The file is Pulleys.");
        var reassigned = (await SourceApi.LookupAsync(api, hashes["gears"])).Match!;
        Assert.Equal(ids["pulleys"], reassigned["document"]!["video"]!["id"]!.GetValue<string>());
        await pacanido.CallAsync(HttpMethod.Post, $"admin/libraries/{library}/handover", new { plugin = source, videos = new[] { local["gears"] } });
        var after = await pacanido.WaitForMatchesAsync(source, Files.Length, m => m["gears.mp4"].State != "none");
        gears = await Local("gears");
        output.WriteLine($"gears after reassignment: {after["gears.mp4"].State} {after["gears.mp4"].Error} | title \"{PacanidoAdmin.Title(gears)}\" | credits {string.Join(", ", PacanidoAdmin.Linked(gears, "people"))}");
        Assert.Equal("applied", after["gears.mp4"].State);
        Assert.Equal(("Pulleys", local["gears"]), (PacanidoAdmin.Title(gears), gears["id"]!.GetValue<string>()));

        Task<JsonObject> Local(string name) => pacanido.VideoAsync(library, local[name]);
    }

    private static object Video(string reference, string title, params (string Person, string Role)[] credits) =>
        M2Scenario.Create(reference, "video", new { title, credits = credits.Select(c => new { personId = c.Person, role = c.Role }).ToArray() });

    private static async Task EditCreditsAsync(MemberClient admin, Dictionary<string, string> ids, string video, string title, params (string Person, string Role)[] credits)
    {
        var record = await admin.JsonAsync($"/api/web/records/{ids[video]}");
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ids[video], "video", record["revision"]!.GetValue<int>(),
            new { title, credits = credits.Select(c => new { personId = ids[c.Person], role = c.Role }).ToArray() }));
    }

    private static async Task MergeAsync(MemberClient admin, string survivor, string retired)
    {
        const string merges = "/api/web/review/merges";
        var preview = await admin.PostAsync<JsonObject>($"{merges}/preview", new { survivorId = survivor, retiredId = retired });
        Assert.True(preview["previewToken"] is not null, preview.ToJsonString());
        await M2Scenario.ReadCreatedAsync<JsonObject>(await admin.SendAsync(HttpMethod.Post, merges, new
        {
            survivorId = survivor,
            retiredId = retired,
            reason = "Both records describe the same person.",
            previewToken = preview["previewToken"]!.GetValue<string>(),
        }));
    }

    /// <summary>The video edit form of pacanido: the complete fields and links, with the title changed.</summary>
    private static async Task EditTitleAsync(PacanidoInstance pacanido, string library, string video, string title, bool locked)
    {
        var current = await pacanido.VideoAsync(library, video);
        var fields = current["fields"]!.DeepClone().AsObject();
        fields["title"] = title;
        var associations = current["associations"]!.AsArray()
            .Select(a => new { recordId = a!["recordId"]!.GetValue<string>(), role = a["role"]?.GetValue<string>(), sortOrder = a["sortOrder"]?.GetValue<int?>() })
            .ToArray();
        await pacanido.CallAsync(HttpMethod.Put, $"admin/libraries/{library}/videos/{video}", new { fields, associations, locked },
            ifMatch: $"\"{current["revision"]!.GetValue<long>()}\"");
    }

    private static async Task<List<string>> CreditsAsync(HttpClient api, string hash)
    {
        var document = (await SourceApi.LookupAsync(api, hash)).Match!["document"]!;
        var people = document["people"]!.AsArray().ToDictionary(p => p!["id"]!.GetValue<string>(), p => p!["name"]!.GetValue<string>());
        return [.. document["credits"]!.AsArray()
            .Select(c => $"{people[c!["personId"]!.GetValue<string>()]} ({c["role"]!.GetValue<string>()})")
            .Order(StringComparer.Ordinal)];
    }
}
