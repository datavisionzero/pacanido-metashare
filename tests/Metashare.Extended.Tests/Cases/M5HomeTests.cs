using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-01 and the community dashboard (vision: dashboards): Home lists recently added videos and recently updated
/// records of every type from the published catalog only. Archived, withheld, and unpublished records stay out, and
/// a hidden value never reaches Home.
/// </summary>
public sealed class M5HomeTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M5-01")]
    public async Task Home_lists_recently_added_videos_and_recently_updated_records_from_the_published_catalog_only()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "North Pier" }),
            M2Scenario.Create("p", "person", new { name = "Ada Lindqvist" }),
            M2Scenario.Create("v1", "video", new { title = "Alpha harbor", studioIds = new[] { "s" }, publishedOn = "2020-02-02" }),
            M2Scenario.Create("v2", "video", new { title = "Bravo lighthouse" }),
            M2Scenario.Create("v3", "video", new { title = "Charlie quay" }));
        var home = await world.Reader.GetAsync<JsonObject>("/api/web/home");
        // Nothing changed after publication yet.
        Assert.Empty(home["recentlyUpdated"]!.AsArray());
        // Recently added carries the visible studio and the release date, as Browse does.
        var alpha = home["recentlyAdded"]!.AsArray().Single(v => v!["id"]!.GetValue<string>() == ids["v1"])!;
        Assert.Equal("North Pier", alpha["studios"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("2020-02-02", alpha["publishedOn"]!.GetValue<string>());

        // Later: the person and two videos are edited, a pending proposal edits the studio, v3 is archived.
        await share.AdvanceAsync(TimeSpan.FromMinutes(5), admin, world.Carla, world.Cleo, world.Reader);
        foreach (var (key, type, change) in new[] { ("p", "person", "name"), ("v1", "video", "title"), ("v3", "video", "title") })
        {
            var current = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{ids[key]}");
            var document = current.Document.DeepClone().AsObject();
            document["description"] = $"Updated {change}.";
            await admin.PublishDirectlyAsync(M2Scenario.Edit(ids[key], type, current.Revision, document));
            await share.AdvanceAsync(TimeSpan.FromMinutes(1), admin, world.Carla, world.Cleo, world.Reader);
        }
        var studio = await admin.GetAsync<RecordDetailDto>($"/api/web/records/{ids["s"]}");
        var proposed = studio.Document.DeepClone().AsObject();
        proposed["description"] = "Proposed only.";
        await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["s"], "studio", studio.Revision, proposed));
        await admin.ArchiveAsync(ids["v3"]);

        home = await world.Reader.GetAsync<JsonObject>("/api/web/home");
        var updated = home["recentlyUpdated"]!.AsArray();
        // Newest first; the archived video and the studio with only a pending proposal are absent.
        Assert.Equal([ids["v1"], ids["p"]], updated.Select(u => u!["id"]!.GetValue<string>()));
        Assert.Equal(["video", "person"], updated.Select(u => u!["type"]!.GetValue<string>()));
        Assert.Equal(["Alpha harbor", "Ada Lindqvist"], updated.Select(u => u!["name"]!.GetValue<string>()));
        Assert.DoesNotContain(home["recentlyAdded"]!.AsArray(), v => v!["id"]!.GetValue<string>() == ids["v3"]);

        // A content report hides v1's release date and withholds the person: neither reaches Home.
        await admin.DecideAsync((await world.Cleo.ReportFieldAsync(ids["v1"], "publishedOn")).Str("subjectKey"), "hide", "Wrong and abusive.");
        await admin.DecideAsync((await world.Cleo.ReportRecordAsync(ids["p"])).Str("subjectKey"), "hide", "Spam entry.");
        var text = (await world.Reader.GetAsync<JsonObject>("/api/web/home")).ToJsonString();
        Assert.DoesNotContain("2020-02-02", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada Lindqvist", text, StringComparison.Ordinal);
        Assert.Contains("Alpha harbor", text, StringComparison.Ordinal);
    }
}
