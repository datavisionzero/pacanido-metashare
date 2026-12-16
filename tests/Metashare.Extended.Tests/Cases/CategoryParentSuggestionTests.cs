using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Vision, category records: "Show the parent in selectors and search results." Header search suggestions name the
/// parent of a child category, so equal names under different parents can be told apart.
/// </summary>
public sealed class CategoryParentSuggestionTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Suggestions_and_category_lists_name_the_parent_of_a_child_category()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var r = await admin.PublishDirectlyAsync(
            M2Scenario.Create("music", "category", new { name = "Music" }),
            M2Scenario.Create("jazz", "category", new { name = "Jazz" }),
            M2Scenario.Create("music-live", "category", new { name = "Live", parentId = "music" }),
            M2Scenario.Create("jazz-live", "category", new { name = "Live", parentId = "jazz" }));

        var groups = (await rhea.GetAsync<JsonObject>("/api/web/search/suggestions?q=live"))["groups"]!.AsArray();
        var categories = groups.Single(g => g!["collection"]!.GetValue<string>() == "categories")!["items"]!.AsArray();
        var parents = categories.Select(c => (c!["id"]!.GetValue<string>(), c["parent"]?["name"]?.GetValue<string>())).ToHashSet();
        Assert.Equal(new HashSet<(string, string?)> { (r["music-live"], "Music"), (r["jazz-live"], "Jazz") }, parents);

        // The category list carries the same parent, and a top-level category has none.
        var list = (await rhea.GetAsync<JsonObject>("/api/web/catalog/categories?pageSize=25"))["items"]!.AsArray();
        Assert.Null(list.Single(c => c!["id"]!.GetValue<string>() == r["music"])!["parent"]);
        Assert.Equal(r["jazz"], list.Single(c => c!["id"]!.GetValue<string>() == r["jazz-live"])!["parent"]!["id"]!.GetValue<string>());
    }
}
