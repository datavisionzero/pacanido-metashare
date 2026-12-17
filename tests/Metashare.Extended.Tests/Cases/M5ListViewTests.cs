using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-03: grid and table preferences per member and record type with defaults that depend on artwork, the page sizes
/// 25, 50, and 100 with one consistent order, and a shared record link that is authorized again after sign-in.
/// </summary>
public sealed class M5ListViewTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M5-03")]
    public async Task List_preferences_are_kept_per_member_and_record_type_and_default_by_artwork()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");

        // Artwork off: every type starts in the table, and the page size is 50.
        await admin.SetArtworkAsync(false);
        var initial = await rhea.GetAsync<JsonObject>("/api/web/list-preferences");
        Assert.Equal(50, initial["pageSize"]!.GetValue<int>());
        Assert.Equal("table", initial["defaultView"]!.GetValue<string>());
        Assert.Equal(["table", "table", "table"], Views(initial));

        // Rhea chooses a grid for videos and 25 results; while artwork is off the table stays in effect.
        var changed = await rhea.PutAsync<JsonObject>("/api/web/list-preferences", new { pageSize = 25, views = new { videos = "grid" } });
        Assert.Equal(25, changed["pageSize"]!.GetValue<int>());
        Assert.Equal(["table", "table", "table"], Views(changed));
        Assert.Equal("grid", changed["chosen"]!["views"]!["videos"]!.GetValue<string>());

        // Artwork on: videos, people, and studios start in the grid; Rhea's choices hold per type.
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        Assert.Equal(["grid", "grid", "grid"], Views(await cleo.GetAsync<JsonObject>("/api/web/list-preferences")));
        var withArtwork = await rhea.PutAsync<JsonObject>("/api/web/list-preferences", new { views = new { people = "table" } });
        Assert.Equal(["grid", "table", "grid"], Views(withArtwork));
        Assert.Equal(25, withArtwork["pageSize"]!.GetValue<int>());
        await rhea.PutAsync<JsonObject>("/api/web/list-preferences", new { views = new { videos = "table" } });
        Assert.Equal(["table", "table", "grid"], Views(await rhea.GetAsync<JsonObject>("/api/web/list-preferences")));
        // Cleo's preferences are her own.
        var cleos = await cleo.GetAsync<JsonObject>("/api/web/list-preferences");
        Assert.Equal(["grid", "grid", "grid"], Views(cleos));
        Assert.Equal(50, cleos["pageSize"]!.GetValue<int>());
        // Switching artwork off again keeps the choices and shows tables.
        await admin.SetArtworkAsync(false);
        var off = await rhea.GetAsync<JsonObject>("/api/web/list-preferences");
        Assert.Equal(["table", "table", "table"], Views(off));
        Assert.Equal("table", off["chosen"]!["views"]!["videos"]!.GetValue<string>());

        // Only 25, 50, and 100, and only grid or table.
        Assert.Equal("invalid_page_size", (await rhea.FailAsync(HttpMethod.Put, "/api/web/list-preferences", new { pageSize = 30 }, HttpStatusCode.UnprocessableEntity)).Fields!.Single().Code);
        Assert.Equal("invalid_view", (await rhea.FailAsync(HttpMethod.Put, "/api/web/list-preferences", new { views = new { studios = "cards" } }, HttpStatusCode.UnprocessableEntity)).Fields!.Single().Code);
        using var anonymous = share.NewMember();
        using var signedOut = await anonymous.Http.GetAsync("/api/web/list-preferences", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }

    [Fact]
    [Trait("Case", "M5-03")]
    public async Task Page_sizes_of_25_50_and_100_show_one_consistent_order()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        string[] first = ["Amber", "Birch", "Cobalt", "Dusky", "Ember", "Frosted", "Golden", "Hollow", "Ivory", "Jasper", "Kestrel"];
        string[] second = ["Harbor", "Meadow", "Lantern", "Thicket", "Quarry", "Summit", "Willow", "Canal", "Furnace", "Orchid"];
        var titles = first.SelectMany(a => second.Select(b => $"{a} {b}")).ToList();
        for (var batch = 0; batch < titles.Count; batch += 25)
        {
            await admin.PublishDirectlyAsync([.. titles.Skip(batch).Take(25).Select((t, i) => M2Scenario.Create($"n{batch + i}", "video", new { title = t }, Distinct))]);
        }
        Assert.Equal(110, titles.Count);

        foreach (var sort in new[] { "name", "recent", "releaseDate" })
        {
            var reference = await PagesAsync(rhea, sort, 100);
            Assert.Equal(110, reference.Count);
            Assert.Equal(110, reference.Distinct().Count());
            Assert.Equal(reference, await PagesAsync(rhea, sort, 50));
            Assert.Equal(reference, await PagesAsync(rhea, sort, 25));
            Assert.Equal(reference, await PagesAsync(rhea, sort, 20));
            if (sort == "recent")
            {
                // All 110 were published at the same instant of the fixture clock, so the record ID breaks every tie.
                Assert.Equal(reference.Order(StringComparer.Ordinal), reference);
            }
        }
        // The default is 50, and other sizes are refused.
        Assert.Equal(50, (await rhea.GetAsync<CatalogPageDto>("/api/web/catalog/videos")).PageSize);
        foreach (var size in new[] { 10, 30, 200 })
        {
            Assert.Equal("invalid_page_size", (await rhea.FailAsync(HttpMethod.Get, $"/api/web/catalog/videos?pageSize={size}", null, HttpStatusCode.BadRequest)).Code);
        }
    }

    [Fact]
    [Trait("Case", "M5-03")]
    public async Task A_shared_record_link_is_authorized_again_after_sign_in()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        await share.AddMemberAsync(admin, "reader", "rhea");
        var rae = await share.AddMemberAsync(admin, "reader", "rae");
        var r = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Northern Lights" }),
            M2Scenario.Create("w", "video", new { title = "Salt Marsh" }));
        var link = $"/api/web/records/{r["v"]}";

        // Signed out, the link grants nothing.
        var visitor = share.NewMember();
        using (var response = await visitor.Http.GetAsync(link, TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        // After sign-in the same link opens the record.
        await visitor.SignInAsync("rhea");
        Assert.Equal("Northern Lights", (await visitor.GetAsync<RecordDetailDto>(link)).Document.Str("title"));

        // The server checks every request again: a withheld record and an archived record are not found.
        var subject = (await rae.ReportRecordAsync(r["v"])).Str("subjectKey");
        await mona.DecideAsync(subject, "hide", "Breaks the share rules.");
        await visitor.FailAsync(HttpMethod.Get, link, null, HttpStatusCode.NotFound);
        await mona.ArchiveAsync(r["w"], "Placeholder entry.");
        await visitor.FailAsync(HttpMethod.Get, $"/api/web/records/{r["w"]}", null, HttpStatusCode.NotFound);

        // A suspended member's session no longer opens records.
        await admin.SuspendAsync(visitor.Id(), new { });
        using (var response = await visitor.Http.GetAsync($"/api/web/records/{r["w"]}", TestContext.Current.CancellationToken))
        {
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"Suspended member got {response.StatusCode}.");
        }
    }

    [Fact]
    [Trait("Case", "M5-02")]
    public async Task Artwork_filters_and_the_built_in_views_count_only_images_members_can_see()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);

        var shown = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        var later = await carla.UploadAsync(TestImages.Jpeg(1280, 720));
        await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbor Lights", shown.Id);
        await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Salt Marsh", later.Id);
        var portrait = await carla.UploadAsync(TestImages.Png(300, 400), "portrait");
        var person = await carla.CreateDraftAsync(new { @ref = "new-1", type = "person", action = "create", document = new JsonObject { ["name"] = "Ada Example", ["portraitImageId"] = portrait.Id } });
        var submitted = await carla.PreviewAndSubmitAsync(person);
        if (submitted.Outcome != "published")
        {
            await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        }
        await admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Paper Moon" }),
            M2Scenario.Create("p", "person", new { name = "Bea Lindqvist" }));

        // "total: names" of a list, so a count and its rows are compared together.
        async Task<string> List(string collection, string query)
        {
            var page = await rhea.GetAsync<CatalogPageDto>($"/api/web/catalog/{collection}?{query}");
            return $"{page.Total}: " + string.Join(", ", page.Items.Select(i => i[collection == "videos" ? "title" : "name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        }

        // The built-in views "Videos without covers" and "People without portraits" use artwork=without.
        Assert.Equal("2: Harbor Lights, Salt Marsh", await List("videos", "artwork=with"));
        Assert.Equal("1: Paper Moon", await List("videos", "artwork=without"));
        Assert.Equal("1: Ada Example", await List("people", "artwork=with"));
        Assert.Equal("1: Bea Lindqvist", await List("people", "artwork=without"));

        // A hidden image no longer counts as a cover: the video moves to the view without covers.
        await admin.SetVisibilityAsync(later.Id, hidden: true);
        Assert.Equal("1: Harbor Lights", await List("videos", "artwork=with"));
        Assert.Equal("2: Paper Moon, Salt Marsh", await List("videos", "artwork=without"));
        await admin.SetVisibilityAsync(portrait.Id, hidden: true);
        Assert.Equal("0: ", await List("people", "artwork=with"));
        Assert.Equal("2: Ada Example, Bea Lindqvist", await List("people", "artwork=without"));
        Assert.Equal("invalid_filter", (await rhea.FailAsync(HttpMethod.Get, "/api/web/catalog/tags?artwork=with", null, HttpStatusCode.BadRequest)).Code);
    }

    /// <summary>Similar generated titles are distinct videos; the duplicate check asks for this explanation.</summary>
    internal const string Distinct = "A different video with a similar title.";

    private static async Task<List<string>> PagesAsync(MemberClient member, string sort, int size)
    {
        var ids = new List<string>();
        for (var page = 1; ; page++)
        {
            var result = await member.GetAsync<CatalogPageDto>($"/api/web/catalog/videos?sort={sort}&pageSize={size}&page={page}");
            ids.AddRange(result.Items.Select(i => i.Str("id")));
            if (page * size >= result.Total)
            {
                return ids;
            }
        }
    }

    private static string[] Views(JsonObject preferences) =>
        [.. new[] { "videos", "people", "studios" }.Select(t => preferences["views"]![t]!.GetValue<string>())];
}
