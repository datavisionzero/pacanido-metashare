using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// API behaviours the vision states that no earlier test asserted through the API itself: alias search and relevance
/// ranking in <c>POST v1/search</c>, share requirements marked <c>requiredBy: "share"</c> in the Contribution API
/// capabilities, and the explanation of a blocked hash on both Contribution API write paths.
/// </summary>
public sealed class ClosureApiTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-06")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Source_search_finds_alternative_names_returns_the_primary_name_and_ranks_by_relevance_with_id_ties()
    {
        // Vision: search "considers primary and alternative names and titles ... Results show each record once under its
        // primary name"; "Rank v1/search results by relevance with stable IDs breaking ties."; aliases stay out of the
        // published representation.
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Harbor Lights", alternativeTitles = new[] { "Phares du port" } }),
            M2Scenario.Create("prefix", "person", new { name = "Taylor Brook" }),
            M2Scenario.Create("alias", "person", new { name = "Jo Smith", alternativeNames = new[] { "Taylor" } }),
            M2Scenario.Create("word", "person", new { name = "Sam Taylor" }, explanation: "A different person."),
            M2Scenario.Create("twin", "person", new { name = "Sam Taylor" }, explanation: "A different person with the same name."),
            M2Scenario.Create("both", "person", new { name = "Taylor", alternativeNames = new[] { "Taylor Brook" } }, explanation: "A different person."));
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);

        // An alternative title finds the video, once, under its primary title, and the alias never appears.
        var video = Assert.Single((await SourceApi.SearchAsync(api, new { collection = "videos", limit = 10, query = "phares du port" })).Items);
        Assert.Equal((ids["v"], "Harbor Lights"), (video["video"]!["id"]!.GetValue<string>(), video["video"]!["title"]!.GetValue<string>()));
        Assert.DoesNotContain("Phares", video.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(video["video"]!["alternativeTitles"]);

        // Exact matches (primary or alternative) come first, then prefixes, then word matches; equal ranks by ID.
        var people = (await SourceApi.SearchAsync(api, new { collection = "people", limit = 10, query = "taylor" })).Items;
        var order = people.Select(p => p["id"]!.GetValue<string>()).ToList();
        string[] exact = [.. new[] { ids["alias"], ids["both"] }.Order(StringComparer.Ordinal)];
        string[] words = [.. new[] { ids["word"], ids["twin"] }.Order(StringComparer.Ordinal)];
        Assert.Equal([.. exact, ids["prefix"], .. words], order);
        Assert.Equal(order.Count, order.Distinct().Count());
        Assert.Equal("Jo Smith", people.Single(p => p["id"]!.GetValue<string>() == ids["alias"])["name"]!.GetValue<string>());
        Assert.All(people, p => Assert.Null(p["alternativeNames"]));

        // The order is stable across pages.
        var first = await SourceApi.SearchAsync(api, new { collection = "people", limit = 3, query = "taylor" });
        var rest = await SourceApi.SearchAsync(api, new { collection = "people", limit = 3, query = "taylor", cursor = first.NextCursor });
        Assert.Equal(order, [.. first.Items.Concat(rest.Items).Select(p => p["id"]!.GetValue<string>())]);
    }

    [Fact]
    [Trait("Case", "M4-08")]
    [Trait("Closure", "untested-behaviours")]
    public async Task Capabilities_mark_share_requirements_with_required_by_share()
    {
        // Vision: "The editor marks required fields; the API returns them" (catalog rules and share requirements).
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var client = new ContributionClient(share, (await world.Carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);

        static JsonObject Field(JsonObject capabilities, string type, string name) =>
            capabilities["recordTypes"]!.AsArray().Single(t => t!["type"]!.GetValue<string>() == type)!["fields"]!.AsArray()
                .Single(f => f!["name"]!.GetValue<string>() == name)!.AsObject();

        var before = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal((true, "catalog"), (Field(before, "video", "title")["required"]!.GetValue<bool>(), Field(before, "video", "title")["requiredBy"]!.GetValue<string>()));
        Assert.False(Field(before, "video", "studioIds")["required"]!.GetValue<bool>());
        Assert.Null(Field(before, "video", "studioIds")["requiredBy"]);

        await world.Admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds", "publishedOn"), ["person"] = new JsonArray("description") });
        var after = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        foreach (var (type, name) in new[] { ("video", "studioIds"), ("video", "publishedOn"), ("person", "description") })
        {
            var field = Field(after, type, name);
            Assert.Equal((true, "share"), (field["required"]!.GetValue<bool>(), field["requiredBy"]!.GetValue<string>()));
        }
        Assert.Equal("catalog", Field(after, "video", "title")["requiredBy"]!.GetValue<string>());
        Assert.Null(Field(after, "video", "description")["requiredBy"]);

        // The preview enforces what the capabilities announce.
        var preview = (await client.PostAsync("proposals/validate", ApiItems.Proposal(ApiItems.Create("v", "video", new { title = "Open water" })), operationKey: null))
            .Expect(HttpStatusCode.OK).Json;
        Assert.False(preview["valid"]!.GetValue<bool>());
        Assert.Equal(["publishedOn", "studioIds"],
            preview["errors"]!.AsArray().Where(e => e!["code"]!.GetValue<string>() == "requirement_missing").Select(e => e!["field"]!.GetValue<string>()).Order());
    }

    [Fact]
    [Trait("Case", "M4-10")]
    [Trait("Closure", "untested-behaviours")]
    public async Task The_contribution_api_explains_why_a_blocked_hash_cannot_be_assigned()
    {
        // Vision: "The web app and Contribution API explain why a blocked hash cannot be assigned."
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Twin peaks of sound" }),
            M2Scenario.Create("b", "video", new { title = "Echo chamber" }));
        var hash = HashScenario.Hash(90);
        var versionId = await world.Carla.AddVersionAsync(ids["a"], hash);
        await world.Cleo.ReportAsync(ids["a"], versionId, "Two different films share this hash.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash), new { decision = "block", reason = "Known collision of two films.", expectArchival = true });

        using var client = new ContributionClient(share, (await world.Carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        var standalone = (await client.PostAsync($"videos/{ids["b"]}/versions", new { oshash = hash })).Expect(HttpStatusCode.Conflict, "hash_blocked");
        AssertExplains(standalone.Json["message"]!.GetValue<string>());

        var proposal = ApiItems.Proposal(ApiItems.Create("n", "video", new { title = "Echo chamber, part two" }, new { oshash = hash }));
        var preview = (await client.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        var issue = Assert.Single(preview["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "hash_blocked")!;
        Assert.Equal(("n", "versions[0].oshash"), (issue["ref"]!.GetValue<string>(), issue["field"]!.GetValue<string>()));
        AssertExplains(issue["message"]!.GetValue<string>());

        var submitted = await client.PostAsync("proposals", proposal);
        Assert.False(submitted.Status is HttpStatusCode.Created or HttpStatusCode.OK, submitted.Text);
        Assert.Contains("hash_blocked", submitted.Text, StringComparison.Ordinal);
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM hash_associations WHERE hash = '{hash}' AND state = 'live'"));

        static void AssertExplains(string message)
        {
            Assert.Contains("blocked", message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("collision", message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("while the block is active", message, StringComparison.Ordinal);
        }
    }
}
