using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// "Used by N published videos" counts every video a change to a shared record reaches (vision: shared edits): direct
/// links, and the videos whose complete response includes the record as the owner of a linked studio or the parent of
/// a linked category (vision: complete video responses). Members see the part the catalog lists; reviewers also learn
/// how many videos the list leaves out because members cannot see them.
/// </summary>
public sealed class SharedRecordReachTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-07")]
    public async Task The_usage_count_reaches_owned_studios_and_child_categories_and_reviewers_see_withheld_videos()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var mona = await share.AddModeratorAsync(admin, "mona");
        var p = await admin.PublishDirectlyAsync(
            M2Scenario.Create("ada", "person", new { name = "Ada Okoro" }),
            M2Scenario.Create("music", "category", new { name = "Music" }));
        var s = await admin.PublishDirectlyAsync(
            M2Scenario.Create("signal", "studio", new { name = "Signal Works", ownerPersonId = p["ada"] }),
            M2Scenario.Create("live", "category", new { name = "Live", parentId = p["music"] }));
        var v = await admin.PublishDirectlyAsync(
            M2Scenario.Create("credited", "video", new { title = "Credited", credits = new[] { new { personId = p["ada"], role = "Director" } } }),
            M2Scenario.Create("owned", "video", new { title = "Owned studio", studioIds = new[] { s["signal"] } }),
            M2Scenario.Create("both", "video", new
            {
                title = "Both ways",
                studioIds = new[] { s["signal"] },
                credits = new[] { new { personId = p["ada"], role = "Actor" } },
            }),
            M2Scenario.Create("hidden", "video", new { title = "Withheld later", studioIds = new[] { s["signal"] } }),
            M2Scenario.Create("child", "video", new { title = "Child category", categoryIds = new[] { s["live"] } }),
            M2Scenario.Create("parent", "video", new { title = "Parent category", categoryIds = new[] { p["music"] } }),
            M2Scenario.Create("other", "video", new { title = "Unrelated" }));
        // A video withheld after a content report stays out of every member list.
        var subject = (await rhea.ReportFieldAsync(v["hidden"], "title", "This title is a slur.")).Str("subjectKey");
        await mona.DecideAsync(subject, "hide", "Breaks the share rules.");

        async Task<string[]> Titles(string query) =>
            [.. (await cleo.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?{query}")).Items.Select(i => i.Str("title")).Order(StringComparer.Ordinal)];

        // The person's list covers credits and the studio the person owns, each video once; the withheld one stays out.
        Assert.Equal(["Both ways", "Credited"], await Titles($"person={p["ada"]}"));
        Assert.Equal(["Both ways", "Credited", "Owned studio"], await Titles($"person={p["ada"]}&personStudios=true"));
        Assert.Equal(["Child category", "Parent category", "Unrelated"], await Titles($"personNot={p["ada"]}&personStudios=true"));
        Assert.Equal(["Child category", "Parent category"], await Titles($"category={p["music"]}&categoryChildren=true"));
        // The option needs a person, a yes or no value, and no credit role, which a studio link does not have.
        foreach (var query in new[] { "personStudios=true", $"person={p["ada"]}&personStudios=yes", $"person={p["ada"]}&personStudios=true&personRole=Actor" })
        {
            Assert.Equal("personStudios", Assert.Single((await cleo.FailAsync(HttpMethod.Get, $"/api/web/catalog/videos?{query}", null, HttpStatusCode.BadRequest)).Fields!).Field);
        }

        // Reviewers learn the full reach and the part the member list cannot show, with the filter of that list.
        var person = await mona.GetAsync<JsonObject>($"/api/web/review/records/{p["ada"]}/reach");
        Assert.Equal((4, 3, 1), (person["videos"]!.GetValue<int>(), person["listed"]!.GetValue<int>(), person["notListed"]!.GetValue<int>()));
        Assert.Equal("true", person["filters"]!.Str("personStudios"));
        var studio = await mona.GetAsync<JsonObject>($"/api/web/review/records/{s["signal"]}/reach");
        Assert.Equal((3, 2, 1), (studio["videos"]!.GetValue<int>(), studio["listed"]!.GetValue<int>(), studio["notListed"]!.GetValue<int>()));
        var category = await mona.GetAsync<JsonObject>($"/api/web/review/records/{p["music"]}/reach");
        Assert.Equal((2, 2, 0), (category["videos"]!.GetValue<int>(), category["listed"]!.GetValue<int>(), category["notListed"]!.GetValue<int>()));
        Assert.Equal("true", category["filters"]!.Str("categoryChildren"));

        // Members never learn about withheld videos: the reach is for reviewers, and videos have none.
        foreach (var member in new[] { rhea, cleo })
        {
            await member.FailAsync(HttpMethod.Get, $"/api/web/review/records/{p["ada"]}/reach", null, HttpStatusCode.Forbidden);
        }
        await mona.FailAsync(HttpMethod.Get, $"/api/web/review/records/{v["owned"]}/reach", null, HttpStatusCode.NotFound);
    }
}
