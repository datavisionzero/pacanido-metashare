using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-02: catalog search across names and aliases with accent, umlaut, and typo tolerance, one primary result per
/// record, combined and excluded filters, private saved searches that run against the current catalog, and lookups
/// that never become saved searches. Decision record 0025 describes the rules.
/// </summary>
public sealed class M5SearchTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Search_finds_records_by_alias_accent_umlaut_spelling_and_typo_and_shows_each_record_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Jürgen Müller", alternativeNames = new[] { "Jay Stonebridge" } }),
            M2Scenario.Create("q", "person", new { name = "Odette Varga" }),
            M2Scenario.Create("s", "studio", new { name = "Café Lumière" }),
            M2Scenario.Create("v", "video", new { title = "Harbor at Dawn", alternativeTitles = new[] { "Harbor Lights", "Morning Tide" } }),
            M2Scenario.Create("w", "video", new { title = "Quiet Fields" }));

        async Task<CatalogPageDto> Search(string collection, string q) =>
            await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/{collection}?q={Uri.EscapeDataString(q)}");

        // Umlaut spellings: "Mueller" and "Muller" find "Müller", with the primary name and no alternative named.
        foreach (var spelling in new[] { "Mueller", "Muller", "müller", "JURGEN MUELLER" })
        {
            var page = await Search("people", spelling);
            Assert.Equal(1, page.Total);
            Assert.Equal(ids["p"], page.Items.Single().Str("id"));
            Assert.Equal("Jürgen Müller", page.Items.Single().Str("name"));
            Assert.Null(page.Items.Single()["matchedName"]);
        }
        // Accents are ignored.
        Assert.Equal(ids["s"], (await Search("studios", "cafe lumiere")).Items.Single().Str("id"));
        // An alias finds the record under its primary name and names the alias that matched.
        var alias = (await Search("people", "stonebridge")).Items.Single();
        Assert.Equal(("Jürgen Müller", "Jay Stonebridge"), (alias.Str("name"), alias.Str("matchedName")));
        var title = (await Search("videos", "morning tide")).Items.Single();
        Assert.Equal(("Harbor at Dawn", "Morning Tide"), (title.Str("title"), title.Str("matchedName")));
        // Minor typos: a missing, a swapped, and a wrong letter.
        foreach (var typo in new[] { "Muler", "Jürgne", "Odete Varga", "Harbr at Dawn" })
        {
            var collection = typo.StartsWith("Harb", StringComparison.Ordinal) ? "videos" : "people";
            var page = await Search(collection, typo);
            Assert.True(page.Total >= 1, $"No result for a minor typo ({typo}).");
        }
        Assert.Equal(ids["q"], (await Search("people", "Odete Varga")).Items[0].Str("id"));
        // Primary title and two alternatives all contain "harbor": still one result, under the primary title.
        var harbor = await Search("videos", "harbor");
        Assert.Equal(1, harbor.Total);
        Assert.Equal("Harbor at Dawn", harbor.Items.Single().Str("title"));
        Assert.Null(harbor.Items.Single()["matchedName"]);
        // Exact matches rank first; a short query is not typo-matched.
        Assert.Equal(0, (await Search("videos", "Fiel")).Items.Count(i => i.Str("id") != ids["w"]));
        Assert.Equal(0, (await Search("people", "zzzz")).Total);
        // The record ID matches exactly.
        Assert.Equal(ids["v"], (await Search("videos", ids["v"])).Items.Single().Str("id"));

        // Suggestions group the same matches by record type.
        var suggestions = await rhea.GetAsync<JsonObject>("/api/web/search/suggestions?q=mueller");
        var people = suggestions["groups"]!.AsArray().Single(g => g!["collection"]!.GetValue<string>() == "people")!;
        Assert.Equal(1, people["total"]!.GetValue<int>());
        Assert.Equal("Jürgen Müller", people["items"]![0]!["name"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Filters_combine_any_all_and_exclusion_and_every_order_pages_without_overlap()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var r = await admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "studio", new { name = "Amberline" }),
            M2Scenario.Create("b", "studio", new { name = "Bluecrest" }),
            M2Scenario.Create("c", "studio", new { name = "Copperfield Works" }),
            M2Scenario.Create("p1", "person", new { name = "Paloma Reyes" }),
            M2Scenario.Create("p2", "person", new { name = "Tobias Lindqvist" }),
            M2Scenario.Create("t", "tag", new { name = "Trailer" }),
            M2Scenario.Create("f", "tag", new { name = "Feature" }));
        object Credits(params (string Person, string Role)[] credits) => credits.Select(c => new { personId = r[c.Person], role = c.Role }).ToArray();
        var v = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Northern Lights", studioIds = new[] { r["a"] }, credits = Credits(("p1", "Actor"), ("p2", "Actor")), publishedOn = "2020-05-01" }),
            M2Scenario.Create("v2", "video", new { title = "Salt Marsh", studioIds = new[] { r["b"] }, credits = Credits(("p1", "Actor"), ("p2", "Director")), tagIds = new[] { r["t"] }, publishedOn = "2021-05-01" }),
            M2Scenario.Create("v3", "video", new { title = "Glass Orchard", studioIds = new[] { r["a"] }, credits = Credits(("p1", "Actor")), publishedOn = "2022-05-01" }),
            M2Scenario.Create("v4", "video", new { title = "Iron Bridge", studioIds = new[] { r["c"] }, credits = Credits(("p1", "Actor"), ("p2", "Actor")) }),
            M2Scenario.Create("v5", "video", new { title = "Velvet Canyon", studioIds = new[] { r["b"] }, credits = Credits(("p1", "Actor"), ("p2", "Actor")), tagIds = new[] { r["f"] }, publishedOn = "2023-05-01" }),
            M2Scenario.Create("v6", "video", new { title = "Paper Moon" }));
        await admin.AddVersionAsync(v["v1"], new { oshash = PacanidoFixture.NewUnknownOsHash(), width = 1920, height = 1080, durationSeconds = 1800.0 });
        await admin.AddVersionAsync(v["v3"], new { oshash = PacanidoFixture.NewUnknownOsHash(), width = 1280, height = 720, durationSeconds = 600.0 });

        async Task<string[]> Titles(string query) =>
            [.. (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}")).Items.Select(i => i.Str("title")).Order(StringComparer.Ordinal)];

        // The vision's example: either of two studios, both people, and nothing tagged Trailer.
        Assert.Equal(["Northern Lights", "Velvet Canyon"], await Titles($"studio={r["a"]},{r["b"]}&person={r["p1"]},{r["p2"]}&personMode=all&tagNot={r["t"]}"));
        Assert.Equal(["Glass Orchard", "Northern Lights", "Salt Marsh", "Velvet Canyon"], await Titles($"studio={r["a"]},{r["b"]}"));
        Assert.Empty(await Titles($"studio={r["a"]},{r["b"]}&studioMode=all"));
        Assert.Equal(["Salt Marsh"], await Titles($"person={r["p2"]}&personRole=Director"));
        Assert.Equal(["Iron Bridge", "Northern Lights", "Velvet Canyon"], await Titles($"person={r["p2"]}&personRole=Actor"));
        Assert.Equal(["Glass Orchard", "Iron Bridge", "Northern Lights", "Paper Moon", "Velvet Canyon"], await Titles($"tagNot={r["t"]}"));
        // Text and filters together; dates, versions, resolution, duration, and missing metadata.
        Assert.Equal(["Northern Lights"], await Titles($"q=northern&studio={r["a"]}"));
        Assert.Equal(["Glass Orchard", "Salt Marsh"], await Titles("releasedFrom=2021-01-01&releasedTo=2022-12-31"));
        Assert.Equal(["Glass Orchard", "Northern Lights"], await Titles("versions=with"));
        Assert.Equal(["Northern Lights"], await Titles("resolution=fhd,uhd"));
        Assert.Equal(["Glass Orchard"], await Titles("durationMax=15"));
        Assert.Equal(["Paper Moon"], await Titles("missing=studioIds"));
        Assert.Equal(["Iron Bridge", "Paper Moon"], await Titles("missing=publishedOn"));
        Assert.Equal(["Iron Bridge", "Paper Moon"], await Titles("incomplete=true"));
        // The videos that use a record, as its record page lists them.
        Assert.Equal(["Glass Orchard", "Iron Bridge", "Northern Lights", "Salt Marsh", "Velvet Canyon"], await Titles($"person={r["p1"]}"));
        // Invalid filters fail with the parameter named, and video filters do not apply to other types.
        var invalid = await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/videos?studioMode=some&studio=x1", null, HttpStatusCode.BadRequest);
        Assert.Equal(("invalid_filter", "studioMode"), (invalid.Code, invalid.Fields!.Single().Field));
        Assert.Equal("invalid_filter", (await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/people?studio=x1", null, HttpStatusCode.BadRequest)).Code);
        Assert.Equal("invalid_filter", (await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/videos?colour=red", null, HttpStatusCode.BadRequest)).Code);
        Assert.Equal("artwork_disabled", (await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/videos?artwork=without", null, HttpStatusCode.BadRequest)).Code);

        // Sixty more videos with shared release dates: every order pages through the same set without overlap or gaps.
        string[] first = ["Amber", "Birch", "Cobalt", "Dusky", "Ember", "Frosted"];
        string[] second = ["Harbor", "Meadow", "Lantern", "Thicket", "Quarry", "Summit", "Willow", "Canal", "Furnace", "Orchid"];
        var titles = first.SelectMany(a => second.Select(b => $"{a} {b}")).ToList();
        for (var batch = 0; batch < titles.Count; batch += 20)
        {
            await admin.PublishDirectlyAsync([.. titles.Skip(batch).Take(20).Select((t, i) =>
                M2Scenario.Create($"n{batch + i}", "video", (batch + i) % 3 == 0 ? new JsonObject { ["title"] = t } : new JsonObject { ["title"] = t, ["publishedOn"] = $"201{(batch + i) % 2}-01-01" }, M5ListViewTests.Distinct))]);
        }
        foreach (var sort in new[] { "name", "recent", "releaseDate", "relevance" })
        {
            var query = sort == "relevance" ? "q=a&sort=relevance" : $"sort={sort}";
            var whole = (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}&pageSize=100")).Items.Select(i => i.Str("id")).ToList();
            var paged = new List<string>();
            for (var page = 1; page <= 4; page++)
            {
                var result = await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}&pageSize=25&page={page}");
                Assert.Equal(whole.Count, result.Total);
                paged.AddRange(result.Items.Select(i => i.Str("id")));
            }
            Assert.Equal(whole, paged);
            Assert.Equal(whole.Count, whole.Distinct().Count());
            // The same order in the next request: repeated reads agree.
            Assert.Equal(whole, (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}&pageSize=100")).Items.Select(i => i.Str("id")).ToList());
        }
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Filters_and_search_see_only_what_members_see()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rae = await share.AddMemberAsync(admin, "reader", "rae");
        var r = await admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Mooncrest Pictures" }),
            M2Scenario.Create("t", "tag", new { name = "Lighthouse" }),
            M2Scenario.Create("p", "person", new { name = "Wendell Okafor", alternativeNames = new[] { "Quillwort Okafor" } }));
        var v = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Harbor Watch", studioIds = new[] { r["s"] }, tagIds = new[] { r["t"] }, publishedOn = "2020-01-01" }),
            M2Scenario.Create("w", "video", new { title = "Pier Watch", tagIds = new[] { r["t"] } }));
        // A Moderator hides Harbor Watch's tags and release date, the studio's name, and the person's alternative name.
        foreach (var subject in new[]
        {
            (await rae.ReportFieldAsync(v["v"], "tagIds")).Str("subjectKey"),
            (await rae.ReportFieldAsync(v["v"], "publishedOn")).Str("subjectKey"),
            (await rae.ReportFieldAsync(r["s"], "name")).Str("subjectKey"),
            (await rae.ReportFieldAsync(r["p"], "alternativeNames")).Str("subjectKey"),
        })
        {
            await mona.DecideAsync(subject, "hide", "Breaks the share rules.");
        }

        async Task<string[]> Titles(string query) =>
            [.. (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}")).Items.Select(i => i.Str("title")).Order(StringComparer.Ordinal)];
        // A hidden tag link neither matches nor excludes; the withheld studio matches nothing.
        Assert.Equal(["Pier Watch"], await Titles($"tag={r["t"]}"));
        Assert.Equal(["Harbor Watch"], await Titles($"tagNot={r["t"]}"));
        Assert.Empty(await Titles($"studio={r["s"]}"));
        Assert.Equal(["Harbor Watch", "Pier Watch"], await Titles("missing=studioIds"));
        // The hidden release date is missing for members and matches no date range.
        Assert.Empty(await Titles("releasedFrom=2019-01-01"));
        Assert.Equal(["Harbor Watch", "Pier Watch"], await Titles("missing=publishedOn"));
        // Hidden names and withheld records never match a search, and lists show no hidden values.
        Assert.Equal(0, (await rhea.GetAsync<CatalogPageDto>("/api/web/catalog/people?q=quillwort")).Total);
        Assert.Equal(0, (await rhea.GetAsync<CatalogPageDto>("/api/web/catalog/studios?q=mooncrest")).Total);
        var listed = await rhea.GetAsync<JsonObject>("/api/web/catalog/videos?q=watch");
        Assert.DoesNotContain("Mooncrest", listed.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("2020-01-01", listed.ToJsonString(), StringComparison.Ordinal);
        var suggestions = (await rhea.GetAsync<JsonObject>("/api/web/search/suggestions?q=okafor")).ToJsonString();
        Assert.DoesNotContain("Quillwort", suggestions, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Saved_searches_are_private_and_reopen_against_the_current_catalog()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var r = await admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Amberline" }),
            M2Scenario.Create("v", "video", new { title = "Northern Lights" }),
            M2Scenario.Create("w", "video", new { title = "Northern Fields", studioIds = new[] { "s" } }));

        // Saving is explicit; the stored parameters are canonical.
        var saved = await rhea.PostAsync<JsonObject>("/api/web/saved-searches",
            new { name = "Northern without studio", collection = "videos", parameters = new Dictionary<string, string> { ["missing"] = "studioIds", ["q"] = " northern ", ["sort"] = "name" } });
        var id = saved.Str("id");
        Assert.Equal("{\"missing\":\"studioIds\",\"q\":\"northern\",\"sort\":\"name\"}", saved["parameters"]!.ToJsonString());
        Assert.Single((await rhea.GetAsync<JsonObject>("/api/web/saved-searches"))["items"]!.AsArray());

        // Other members cannot see, run, change, or delete it, and their list stays empty.
        Assert.Empty((await cleo.GetAsync<JsonObject>("/api/web/saved-searches"))["items"]!.AsArray());
        await cleo.FailAsync(HttpMethod.Get, $"/api/web/saved-searches/{id}", null, HttpStatusCode.NotFound);
        await cleo.FailAsync(HttpMethod.Put, $"/api/web/saved-searches/{id}", new { name = "Mine now" }, HttpStatusCode.NotFound);
        await cleo.FailAsync(HttpMethod.Delete, $"/api/web/saved-searches/{id}", null, HttpStatusCode.NotFound);
        // Signed out, nothing is reachable.
        using (var anonymous = share.NewMember())
        {
            using var response = await anonymous.Http.GetAsync($"/api/web/saved-searches/{id}", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // Reopening runs against the current catalog: after a contributor adds the missing studio, the list shrinks.
        async Task<string[]> Run()
        {
            var search = await rhea.GetAsync<JsonObject>($"/api/web/saved-searches/{id}");
            var query = string.Join('&', search["parameters"]!.AsObject().Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!.GetValue<string>())}"));
            return [.. (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/{search.Str("collection")}?{query}")).Items.Select(i => i.Str("title"))];
        }
        Assert.Equal(["Northern Lights"], await Run());
        var current = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{r["v"]}");
        var document = current.Document.DeepClone().AsObject();
        document["studioIds"] = new JsonArray(r["s"]);
        await admin.PublishDirectlyAsync(M2Scenario.Edit(r["v"], "video", current.Revision, document));
        Assert.Empty(await Run());

        // Names are unique per member, ignoring case; another member may use the same name.
        var duplicate = await rhea.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = "NORTHERN  without studio", collection = "videos", parameters = new { } }, HttpStatusCode.Conflict);
        Assert.Equal("name_taken", duplicate.Code);
        await cleo.PostAsync<JsonObject>("/api/web/saved-searches", new { name = "Northern without studio", collection = "videos", parameters = new { } });
        // Invalid parameters are refused, so a saved search always runs.
        Assert.Equal("invalid_filter", (await rhea.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = "Broken", collection = "people", parameters = new { studio = r["s"] } }, HttpStatusCode.BadRequest)).Code);

        // Rename, then delete.
        var renamed = await rhea.PutAsync<JsonObject>($"/api/web/saved-searches/{id}", new { name = "Studio missing" });
        Assert.Equal("Studio missing", renamed.Str("name"));
        Assert.Equal("studioIds", renamed["parameters"]!["missing"]!.GetValue<string>());
        using (var deleted = await rhea.SendAsync(HttpMethod.Delete, $"/api/web/saved-searches/{id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        await rhea.FailAsync(HttpMethod.Get, $"/api/web/saved-searches/{id}", null, HttpStatusCode.NotFound);
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM saved_searches"));
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task A_lookup_never_creates_a_saved_search_and_leaves_no_trace_of_the_hash()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Northern Lights" }));
        var unknown = PacanidoFixture.NewUnknownOsHash();
        var key = await rhea.CreateApiKeyAsync("Library");
        using var api = share.NewApiClient(key.Secret);

        // A lookup through the Metadata Source API, a list search, and suggestions with the hash.
        var (status, _) = await SourceApi.LookupAsync(api, unknown);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(0, (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?q={unknown}")).Total);
        Assert.Empty((await rhea.GetAsync<JsonObject>($"/api/web/search/suggestions?q={unknown}"))["groups"]!.AsArray());
        // Nothing was saved, and saving a search with the hash is refused, in the text or the name.
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM saved_searches"));
        var refused = await rhea.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = "My file", collection = "videos", parameters = new { q = unknown } }, HttpStatusCode.BadRequest);
        Assert.Equal("lookup_not_saved", refused.Code);
        Assert.DoesNotContain(unknown, refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("lookup_not_saved", (await rhea.FailAsync(HttpMethod.Post, "/api/web/saved-searches",
            new { name = $"File {unknown.ToUpperInvariant()}", collection = "videos", parameters = new { } }, HttpStatusCode.BadRequest)).Code);
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM saved_searches"));

        // No table holds the unknown hash in any spelling.
        foreach (var table in await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY 1"))
        {
            Assert.True(await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM {table} t WHERE t::text ILIKE '%{unknown}%'") == 0,
                $"Table {table} holds an unknown lookup hash.");
        }
    }
}
