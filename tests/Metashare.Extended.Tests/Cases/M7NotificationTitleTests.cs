using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M7-03: a notice names the first affected record and counts the others when the list is read, the stored notice
/// still holds only kinds and IDs, and a content restriction removes the title from the notice at once (decision
/// records 0028 #7 and 0034 #6).
/// </summary>
public sealed class M7NotificationTitleTests(PostgresFixture postgres)
{
    private const string Title = "Lighthouse keepers";

    [Fact]
    [Trait("Case", "M7-03")]
    public async Task Notices_name_the_first_record_until_a_restriction_withholds_it()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Lighthouse keeper" }));
        var video = ids["v"];
        var id = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Edit(video, "video", 1, new { title = Title }),
            M2Scenario.Create("p", "person", new { name = "Mara Lind" }));
        await world.Admin.RequestChangesAsync(id, 1, "Add the release year.");

        // The author reads the title of the first record and the number of the others.
        var notice = Assert.Single(await world.Carla.NoticesAsync("submission_changes_requested", id));
        Assert.Equal((Title, 1), (notice["recordTitle"]!.GetValue<string>(), notice["otherRecords"]!.GetValue<int>()));
        // The reviewer's notice about the new submission names it too.
        var review = Assert.Single(await world.Admin.NoticesAsync("review_submitted", id));
        Assert.Equal(Title, review["recordTitle"]!.GetValue<string>());

        // The stored notices hold kinds, IDs, and times only, never the title.
        var stored = await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"""
            SELECT count(*) FROM notifications
            WHERE coalesce(data::text, '') ILIKE '%lighthouse%' OR coalesce(subject_id, '') ILIKE '%lighthouse%'
            """);
        Assert.Equal(0, stored);

        // A reviewer hides the video's title. The next read leaves the title out for the author and the reviewer.
        var subject = (await world.Reader.ReportFieldAsync(video, "title", "This title is abusive.")).Str("subjectKey");
        await world.Admin.DecideAsync(subject, "hide", "Breaks the share rules.");
        foreach (var member in new[] { world.Carla, world.Admin })
        {
            var page = await member.GetAsync<JsonObject>("/api/web/notifications?limit=100");
            Assert.DoesNotContain("Lighthouse", page.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        }
        var plain = Assert.Single(await world.Carla.NoticesAsync("submission_changes_requested", id));
        Assert.Null(plain["recordTitle"]);
        Assert.Null(plain["otherRecords"]);
    }

    [Fact]
    [Trait("Case", "M7-03")]
    public async Task A_notice_names_nothing_the_member_may_no_longer_see()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var id = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = "Quiet Pier" }));
        Assert.Equal("Quiet Pier", Assert.Single(await mona.NoticesAsync("review_submitted", id))["recordTitle"]!.GetValue<string>());

        // A reviewer who loses the review permission keeps the notice but no longer reads the title.
        await world.Admin.ChangeRoleAsync(mona.Id(), "contributor");
        var kept = Assert.Single(await mona.NoticesAsync("review_submitted", id));
        Assert.Null(kept["recordTitle"]);
    }
}
