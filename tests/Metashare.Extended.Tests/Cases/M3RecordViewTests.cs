using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-06 and M3-07 on the record page and the member's own reports: a video shows the share's confirmation threshold
/// and, per version, whether the viewer supplied or confirmed it, without naming other members; an own report shows the
/// video title and version label while the video is published and only a neutral marker once it is not.
/// </summary>
public sealed class M3RecordViewTests(PostgresFixture postgres)
{
    private static JsonObject Version(JsonObject record, string versionId) =>
        record["versions"]!.AsArray().Single(v => v!["id"]!.GetValue<string>() == versionId)!.AsObject();

    private static (bool Supplied, bool Confirmed) Flags(JsonObject record, string versionId) =>
        (Version(record, versionId)["suppliedByYou"]!.GetValue<bool>(), Version(record, versionId)["confirmedByYou"]!.GetValue<bool>());

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task A_video_shows_the_confirmation_threshold_and_whether_the_viewer_supplied_or_confirmed_each_version()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetMinimumConfirmationsAsync(2);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Paper boats" }),
            M2Scenario.Create("p", "person", new { name = "Lena Fold" }));
        var (video, person) = (ids["v"], ids["p"]);
        var cut = await world.Carla.AddVersionAsync(video, HashScenario.Hash(81), "Director's cut");
        var broadcast = await world.Carla.AddVersionAsync(video, HashScenario.Hash(82));
        await world.Cleo.ConfirmAsync(video, cut);

        string Path(string id) => $"/api/web/records/{id}";
        var carla = await world.Carla.JsonAsync(Path(video));
        var cleo = await world.Cleo.JsonAsync(Path(video));
        var reader = await world.Reader.JsonAsync(Path(video));
        Assert.Equal((2, 2, 2), (carla["confirmationThreshold"]!.GetValue<int>(), cleo["confirmationThreshold"]!.GetValue<int>(), reader["confirmationThreshold"]!.GetValue<int>()));
        Assert.Equal(((true, false), (true, false)), (Flags(carla, cut), Flags(carla, broadcast)));
        Assert.Equal(((false, true), (false, false)), (Flags(cleo, cut), Flags(cleo, broadcast)));
        Assert.Equal(((false, false), (false, false)), (Flags(reader, cut), Flags(reader, broadcast)));
        Assert.Equal(1, Version(reader, cut)["confirmations"]!.GetValue<int>());

        // The flags never identify the other members, and a non-video record carries neither threshold nor versions.
        var versions = reader["versions"]!.ToJsonString();
        foreach (var other in new[] { "carla", "cleo", world.Carla.Id().ToString(), world.Cleo.Id().ToString() })
        {
            Assert.DoesNotContain(other, versions, StringComparison.OrdinalIgnoreCase);
        }
        var detail = await world.Reader.JsonAsync(Path(person));
        Assert.Null(detail["confirmationThreshold"]);
        Assert.Null(detail["versions"]);

        // The threshold follows the share setting.
        await world.Admin.SetMinimumConfirmationsAsync(3);
        Assert.Equal(3, (await world.Reader.JsonAsync(Path(video)))["confirmationThreshold"]!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task An_own_report_names_the_video_and_version_while_published_and_shows_only_a_neutral_marker_afterwards()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Paper boats" })))["v"];
        var festival = await world.Carla.AddVersionAsync(video, HashScenario.Hash(83), "Festival print");
        var unlabeled = await world.Carla.AddVersionAsync(video, HashScenario.Hash(84));
        var labeledReport = await world.Cleo.ReportAsync(video, festival, "The festival print is a different edit.");
        var unlabeledReport = await world.Cleo.ReportAsync(video, unlabeled, "This file is another film.");

        JsonObject Report(JsonObject list, Guid id) => list["items"]!.AsArray().Single(r => r!["id"]!.GetValue<string>() == id.ToString())!.AsObject();
        var own = await world.Cleo.JsonAsync("/api/web/match-reports");
        var labeled = Report(own, labeledReport);
        Assert.Equal(("Paper boats", "Festival print", false), (labeled["videoTitle"]!.GetValue<string>(), labeled["versionLabel"]!.GetValue<string>(), labeled["noLongerPublished"]!.GetValue<bool>()));
        var plain = Report(own, unlabeledReport);
        Assert.Equal(("Paper boats", false), (plain["videoTitle"]!.GetValue<string>(), plain["noLongerPublished"]!.GetValue<bool>()));
        Assert.Null(plain["versionLabel"]);
        var single = await world.Cleo.JsonAsync($"/api/web/match-reports/{labeledReport}");
        Assert.Equal(("Paper boats", "Festival print"), (single["videoTitle"]!.GetValue<string>(), single["versionLabel"]!.GetValue<string>()));

        // Once the video is archived, the report keeps the member's own text but no longer shows the video's details.
        await world.Admin.ArchiveAsync(video, "The video entry is being reworked.");
        foreach (var report in new[] { Report(await world.Cleo.JsonAsync("/api/web/match-reports"), labeledReport), await world.Cleo.JsonAsync($"/api/web/match-reports/{labeledReport}") })
        {
            Assert.True(report["noLongerPublished"]!.GetValue<bool>());
            Assert.Null(report["videoTitle"]);
            Assert.Null(report["versionLabel"]);
            Assert.Equal("The festival print is a different edit.", report["explanation"]!.GetValue<string>());
            Assert.DoesNotContain("Paper boats", report.ToJsonString(), StringComparison.Ordinal);
        }
    }
}
