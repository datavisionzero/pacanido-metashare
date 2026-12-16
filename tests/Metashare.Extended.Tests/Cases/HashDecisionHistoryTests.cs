using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The history of hash decisions (vision: "The history records each decision, including who lifted a block and when").
/// Moderators and Administrators read who dismissed, removed, reassigned, or blocked a match, who lifted a block, when,
/// and why, newest first, for the whole share and for one match. Other members cannot read it.
/// </summary>
public sealed class HashDecisionHistoryTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-07")]
    public async Task Reviewers_read_who_dismissed_removed_reassigned_blocked_and_lifted_when_and_why()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Glass harbor" }),
            M2Scenario.Create("b", "video", new { title = "Marble staircase" }),
            M2Scenario.Create("c", "video", new { title = "Copper bridge" }));
        var (a, b, c) = (ids["a"], ids["b"], ids["c"]);
        var keep = HashScenario.Hash(4300);
        await world.Carla.AddVersionAsync(a, HashScenario.Hash(4301));
        var dismissedVersion = await world.Carla.AddVersionAsync(a, keep);
        var removedHash = HashScenario.Hash(4302);
        var removedVersion = await world.Carla.AddVersionAsync(a, removedHash);
        await world.Carla.AddVersionAsync(b, HashScenario.Hash(4303));
        var movedHash = HashScenario.Hash(4304);
        var movedVersion = await world.Carla.AddVersionAsync(b, movedHash);
        var blockedHash = HashScenario.Hash(4305);
        var blockedVersion = await world.Carla.AddVersionAsync(a, blockedHash);

        // Four decisions by two reviewers, a minute apart, and a lifted block.
        await world.Cleo.ReportAsync(a, dismissedVersion, "Looks like a different cut.");
        await world.Reader.ReportAsync(a, dismissedVersion, "The runtime is off.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, keep), new { decision = "dismiss", reason = "Both cuts are the same film." });
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await world.Cleo.ReportAsync(a, removedVersion, "This is a trailer.");
        var removed = await HashScenario.LiveAssociationAsync(share, removedHash);
        await mona.DecideAsync(removed, new { decision = "remove", reason = "The file is a trailer.", expectArchival = false });
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await world.Cleo.ReportAsync(b, movedVersion, "Belongs to the bridge film.", c);
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, movedHash),
            new { decision = "reassign", reason = "The file shows the bridge.", expectArchival = false, targetVideoId = c });
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await world.Cleo.ReportAsync(a, blockedVersion, "Two films share this hash.");
        var blocked = await HashScenario.LiveAssociationAsync(share, blockedHash);
        await mona.DecideAsync(blocked, new { decision = "block", reason = "Known collision.", expectArchival = false });
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var blockId = await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT id FROM hash_blocks WHERE hash = '{blockedHash}'");
        await world.Admin.PostAsync<JsonObject>($"/api/web/review/hash-blocks/{blockId}/lift", new { reason = "The second film was removed." });

        var history = (await mona.GetAsync<JsonObject>("/api/web/review/hash-history"))["items"]!.AsArray().Select(e => e!.AsObject()).ToList();
        Assert.Equal(
            [
                ("block_lifted", ShareScenario.AdministratorName, "The second film was removed.", blockedHash, a),
                ("blocked", "mona", "Known collision.", blockedHash, a),
                ("reassigned", ShareScenario.AdministratorName, "The file shows the bridge.", movedHash, b),
                ("removed", "mona", "The file is a trailer.", removedHash, a),
                ("dismissed", ShareScenario.AdministratorName, "Both cuts are the same film.", keep, a),
            ],
            history.Select(e => (e.Str("kind"), e["by"]!.Str("username"), e.Str("reason"), e.Str("oshash"), e["video"]!.Str("id"))));
        Assert.Equal(c, history[2]["targetVideo"]!.Str("id"));
        Assert.Equal([0, 1, 1, 1, 2], history.Select(e => e["resolvedReports"]!.GetValue<int>()));
        var times = history.Select(e => e["at"]!.GetValue<DateTimeOffset>()).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times);
        Assert.Equal(share.Clock.GetUtcNow(), times[0]);

        // The history of one match is the history of its OSHash.
        var forMatch = (await world.Admin.GetAsync<JsonObject>($"/api/web/review/match-reports/{blocked}/history"))["items"]!.AsArray();
        Assert.Equal(["block_lifted", "blocked"], forMatch.Select(e => e!.Str("kind")));

        // Members who are not reviewers cannot read it.
        foreach (var member in new[] { world.Reader, world.Carla })
        {
            using var refused = await member.SendAsync(HttpMethod.Get, "/api/web/review/hash-history");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }
    }
}
