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
            M2Scenario.Create("g1", "studio", new { name = "Anchor Northgate Films" }),
            M2Scenario.Create("g2", "studio", new { name = "Northgate" }),
            M2Scenario.Create("episode", "video", new { title = "Series 585 - North-Shore" }),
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
        // Search still finds similar titles with different episode numbers.
        Assert.Equal(ids["episode"], (await Search("videos", "Series 561 - North-Shore")).Items.Single().Str("id"));
        // Minor typos: a missing, a swapped, and a wrong letter.
        foreach (var (typo, collection, expected) in new[]
        {
            ("Muler", "people", ids["p"]), ("Jürgne", "people", ids["p"]),
            ("Odete Varga", "people", ids["q"]), ("Harbr at Dawn", "videos", ids["v"]),
        })
        {
            var page = await Search(collection, typo);
            Assert.True(page.Total >= 1, $"No result for a minor typo ({typo}).");
            Assert.Equal(expected, page.Items[0].Str("id"));
        }
        // Primary title and two alternatives all contain "harbor": still one result, under the primary title.
        var harbor = await Search("videos", "harbor");
        Assert.Equal(1, harbor.Total);
        Assert.Equal("Harbor at Dawn", harbor.Items.Single().Str("title"));
        Assert.Null(harbor.Items.Single()["matchedName"]);
        // Exact matches rank first, ahead of a name that only contains the text and sorts earlier.
        var northgate = await Search("studios", "northgate");
        Assert.Equal([ids["g2"], ids["g1"]], northgate.Items.Select(i => i.Str("id")));
        // A short query is not typo-matched.
        Assert.Equal(0, (await Search("videos", "Fiel")).Items.Count(i => i.Str("id") != ids["w"]));
        Assert.Equal(0, (await Search("people", "zzzz")).Total);
        // A four-character typo ("Vrga" for "Varga") finds nothing, while the same typo in a longer query does.
        Assert.Equal(0, (await Search("people", "Vrga")).Total);
        Assert.Equal(ids["q"], (await Search("people", "Odette Vrga")).Items[0].Str("id"));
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
            M2Scenario.Create("f", "tag", new { name = "Feature" }),
            M2Scenario.Create("k1", "category", new { name = "Documentary" }),
            M2Scenario.Create("k2", "category", new { name = "Newsreel" }),
            M2Scenario.Create("g1", "genre", new { name = "Drama" }),
            M2Scenario.Create("g2", "genre", new { name = "Comedy" }),
            M2Scenario.Create("o1", "source", new { name = "Harbor Archive" }));
        object Credits(params (string Person, string Role)[] credits) => credits.Select(c => new { personId = r[c.Person], role = c.Role }).ToArray();
        var v = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Northern Lights", studioIds = new[] { r["a"] }, credits = Credits(("p1", "Actor"), ("p2", "Actor")), publishedOn = "2020-05-01" }),
            M2Scenario.Create("v2", "video", new { title = "Salt Marsh", studioIds = new[] { r["b"] }, credits = Credits(("p1", "Actor"), ("p2", "Director")), tagIds = new[] { r["t"] }, publishedOn = "2021-05-01" }),
            M2Scenario.Create("v3", "video", new { title = "Glass Orchard", studioIds = new[] { r["a"] }, credits = Credits(("p1", "Actor")), publishedOn = "2022-05-01" }),
            M2Scenario.Create("v4", "video", new { title = "Iron Bridge", studioIds = new[] { r["c"] }, credits = Credits(("p1", "Actor"), ("p2", "Actor")), categoryIds = new[] { r["k1"] }, genreIds = new[] { r["g1"], r["g2"] } }),
            M2Scenario.Create("v5", "video", new { title = "Velvet Canyon", studioIds = new[] { r["b"] }, credits = Credits(("p1", "Actor"), ("p2", "Actor")), tagIds = new[] { r["f"] }, publishedOn = "2023-05-01" }),
            M2Scenario.Create("v6", "video", new { title = "Paper Moon", categoryIds = new[] { r["k1"], r["k2"] }, genreIds = new[] { r["g1"] }, sourceId = r["o1"] }));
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
        // Categories, genres, and sources filter the same way: any, all, and exclusion.
        Assert.Equal(["Iron Bridge", "Paper Moon"], await Titles($"category={r["k1"]}"));
        Assert.Equal(["Paper Moon"], await Titles($"category={r["k1"]},{r["k2"]}&categoryMode=all"));
        Assert.Equal(["Iron Bridge"], await Titles($"category={r["k1"]}&categoryNot={r["k2"]}"));
        Assert.Equal(["Iron Bridge", "Paper Moon"], await Titles($"genre={r["g1"]},{r["g2"]}"));
        Assert.Equal(["Iron Bridge"], await Titles($"genre={r["g1"]},{r["g2"]}&genreMode=all"));
        Assert.Equal(["Paper Moon"], await Titles($"source={r["o1"]}"));
        Assert.Equal(["Glass Orchard", "Iron Bridge", "Northern Lights", "Salt Marsh", "Velvet Canyon"], await Titles($"sourceNot={r["o1"]}"));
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
    public async Task A_category_filter_can_include_the_child_categories()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var c = await admin.PublishDirectlyAsync(
            M2Scenario.Create("music", "category", new { name = "Music" }),
            M2Scenario.Create("film", "category", new { name = "Film" }));
        var k = await admin.PublishDirectlyAsync(
            M2Scenario.Create("live", "category", new { name = "Live", parentId = c["music"] }),
            M2Scenario.Create("studio", "category", new { name = "Studio sessions", parentId = c["music"] }));
        await admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Concert Hall", categoryIds = new[] { k["live"] } }),
            M2Scenario.Create("v2", "video", new { title = "Album Notes", categoryIds = new[] { c["music"] } }),
            M2Scenario.Create("v3", "video", new { title = "Night Takes", categoryIds = new[] { k["studio"], c["film"] } }),
            M2Scenario.Create("v4", "video", new { title = "Short Film", categoryIds = new[] { c["film"] } }));

        async Task<string[]> Titles(string query) =>
            [.. (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}")).Items.Select(i => i.Str("title")).Order(StringComparer.Ordinal)];

        // By default a category matches only videos linked to it directly.
        Assert.Equal(["Album Notes"], await Titles($"category={c["music"]}"));
        // With child categories, Music also matches Live and Studio sessions.
        Assert.Equal(["Album Notes", "Concert Hall", "Night Takes"], await Titles($"category={c["music"]}&categoryChildren=true"));
        // All of Music (or a child) and Film; and excluding Music with its children.
        Assert.Equal(["Night Takes"], await Titles($"category={c["music"]},{c["film"]}&categoryMode=all&categoryChildren=true"));
        Assert.Empty(await Titles($"category={c["music"]},{c["film"]}&categoryMode=all"));
        Assert.Equal(["Short Film"], await Titles($"categoryNot={c["music"]}&categoryChildren=true&category={c["film"]}"));
        // The option needs a category and a yes or no value.
        Assert.Equal("categoryChildren", Assert.Single((await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/videos?categoryChildren=true", null, HttpStatusCode.BadRequest)).Fields!).Field);
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task The_editors_link_search_finds_existing_records_by_the_same_rules_as_catalog_search()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("p", "person", new { name = "Jürgen Müller", alternativeNames = new[] { "Jay Stonebridge" } }),
            M2Scenario.Create("q", "person", new { name = "Odette Varga" }),
            M2Scenario.Create("s", "studio", new { name = "Café Lumière" }));

        async Task<JsonArray> Candidates(string type, string q) =>
            (await cleo.GetAsync<JsonObject>($"/api/web/records/search?type={type}&q={Uri.EscapeDataString(q)}"))["items"]!.AsArray();

        // Umlaut spellings, case, accents, an alias, and minor typos find the existing record under its primary name.
        foreach (var spelling in new[] { "Mueller", "Muller", "JURGEN MUELLER", "Muler", "Jürgne" })
        {
            var found = await Candidates("person", spelling);
            Assert.True(found.Count >= 1, $"The link search missed a spelling ({spelling}).");
            Assert.Equal(ids["p"], found[0]!["id"]!.GetValue<string>());
            Assert.Equal("Jürgen Müller", found[0]!["name"]!.GetValue<string>());
        }
        var alias = (await Candidates("person", "stonebridge")).Single()!;
        Assert.Equal(("Jürgen Müller", "Jay Stonebridge"), (alias["name"]!.GetValue<string>(), alias["matchedName"]!.GetValue<string>()));
        Assert.Equal(ids["s"], (await Candidates("studio", "cafe lumiere")).Single()!["id"]!.GetValue<string>());
        Assert.Equal(ids["q"], (await Candidates("person", "Odete Varga"))[0]!["id"]!.GetValue<string>());
        // The record ID matches exactly, and the search stays within the type.
        Assert.Equal(ids["p"], (await Candidates("person", ids["p"])).Single()!["id"]!.GetValue<string>());
        Assert.Empty(await Candidates("studio", "Mueller"));
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task External_ids_match_only_exactly_and_custom_fields_of_the_active_profile_filter_videos()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rae = await share.AddMemberAsync(admin, "reader", "rae");
        // A profile with IMDb IDs for videos and people, and a custom text, integer, and yes/no field for videos.
        var definition = ProfileScenario.FilmDefinition();
        definition["labels"]!["videos.customString1"] = "Edition";
        definition["labels"]!["videos.customInteger1"] = "Discs";
        definition["labels"]!["videos.customBoolean1"] = "Restored";
        await admin.PublishProfileAsync(definition);
        var r = await admin.PublishDirectlyAsync(
            M2Scenario.Create("e", "video", new { title = "Engines", externalId1 = "tt0001001", customString1 = "Director's Cut", customInteger1 = 2, customBoolean1 = true }),
            M2Scenario.Create("l", "video", new { title = "Looms", externalId1 = "tt0001002", customString1 = "Theatrical", customInteger1 = 5, customBoolean1 = false }),
            M2Scenario.Create("g", "video", new { title = "Gears" }),
            M2Scenario.Create("p", "person", new { name = "Ada Brightwater", externalId1 = "nm0000001" }));

        async Task<string[]> Titles(string query) =>
            [.. (await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}")).Items.Select(i => i.Str("title")).Order(StringComparer.Ordinal)];

        // An external ID finds its record exactly, per type, and never by prefix, contained text, or similarity.
        Assert.Equal(["Engines"], await Titles("q=tt0001001"));
        Assert.Equal(["Looms"], await Titles("q=tt0001002"));
        Assert.Empty(await Titles("q=tt000100"));
        Assert.Empty(await Titles("q=tt0001003"));
        Assert.Empty(await Titles("q=0001001"));
        Assert.Equal(r["p"], (await rhea.GetAsync<CatalogPageDto>("/api/web/catalog/people?q=nm0000001")).Items.Single().Str("id"));
        Assert.Equal(0, (await rhea.GetAsync<CatalogPageDto>("/api/web/catalog/people?q=tt0001001")).Total);
        Assert.Equal(0, (await rhea.GetAsync<CatalogPageDto>("/api/web/catalog/videos?q=nm0000001")).Total);
        // Suggestions use the same exact match.
        var suggested = (await rhea.GetAsync<JsonObject>("/api/web/search/suggestions?q=tt0001001"))["groups"]!.AsArray();
        Assert.Equal("Engines", suggested.Single()!["items"]![0]!["title"]!.GetValue<string>());

        // Custom fields: yes/no, integer ranges, and contained text, alone and with search text.
        Assert.Equal(["Engines"], await Titles("custom.customBoolean1=true"));
        Assert.Equal(["Looms"], await Titles("custom.customBoolean1=false"));
        Assert.Equal(["Looms"], await Titles("custom.customInteger1=3..10"));
        Assert.Equal(["Engines", "Looms"], await Titles("custom.customInteger1=2.."));
        Assert.Equal(["Engines"], await Titles("custom.customInteger1=..2"));
        Assert.Equal(["Looms"], await Titles("custom.customInteger1=5"));
        Assert.Equal(["Engines"], await Titles("custom.customString1=CUT"));
        Assert.Empty(await Titles("q=looms&custom.customBoolean1=true"));
        Assert.Equal(["Engines"], await Titles($"custom.customBoolean1=true&custom.customInteger1=1..2&custom.customString1={Uri.EscapeDataString("director")}"));
        // A field the active profile does not enable, another type's field, and malformed values answer 400 with the parameter.
        foreach (var (query, parameter) in new[]
        {
            ("custom.customString2=cut", "custom.customString2"),
            ("custom.customBoolean1=maybe", "custom.customBoolean1"),
            ("custom.customInteger1=ten", "custom.customInteger1"),
            ("custom.customInteger1=9..3", "custom.customInteger1"),
            ("custom.externalId1=tt0001001", "custom.externalId1"),
        })
        {
            var invalid = await rhea.FailAsync(HttpMethod.Get, $"/api/web/catalog/videos?{query}", null, HttpStatusCode.BadRequest);
            Assert.Equal(("invalid_filter", parameter), (invalid.Code, invalid.Fields!.Single().Field));
        }
        Assert.Equal("invalid_filter", (await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/people?custom.customBoolean1=true", null, HttpStatusCode.BadRequest)).Code);
        // A saved search keeps a custom filter and reruns it.
        var saved = await rhea.PostAsync<JsonObject>("/api/web/saved-searches",
            new { name = "Restored", collection = "videos", parameters = new Dictionary<string, string> { ["custom.customBoolean1"] = "true" } });
        Assert.Equal("true", saved["parameters"]!["custom.customBoolean1"]!.GetValue<string>());

        // A hidden external ID or custom value no longer matches.
        foreach (var field in new[] { "externalId1", "customString1" })
        {
            await mona.DecideAsync((await rae.ReportFieldAsync(r["e"], field)).Str("subjectKey"), "hide", "Breaks the share rules.");
        }
        Assert.Empty(await Titles("q=tt0001001"));
        Assert.Empty(await Titles("custom.customString1=cut"));
        Assert.Equal(["Looms"], await Titles("q=tt0001002"));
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

        // Editing changes the filters; the next run follows them. A lookup hash is refused here too.
        var edited = await rhea.PutAsync<JsonObject>($"/api/web/saved-searches/{id}", new { parameters = new Dictionary<string, string> { ["studio"] = r["s"], ["q"] = "northern" } });
        Assert.Equal("{\"q\":\"northern\",\"studio\":\"" + r["s"] + "\"}", edited["parameters"]!.ToJsonString());
        Assert.Equal(["Northern Fields", "Northern Lights"], (await Run()).Order(StringComparer.Ordinal));
        Assert.Equal("lookup_not_saved", (await rhea.FailAsync(HttpMethod.Put, $"/api/web/saved-searches/{id}",
            new { parameters = new Dictionary<string, string> { ["q"] = PacanidoFixture.KnownOsHash } }, HttpStatusCode.BadRequest)).Code);
        await rhea.PutAsync<JsonObject>($"/api/web/saved-searches/{id}", new { parameters = new Dictionary<string, string> { ["missing"] = "studioIds", ["q"] = "northern" } });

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
