using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-13 across the strands, through the real endpoints: what a merge does with the open requests, reports, and blocks
/// that involve the retired record; a merge into an archived record's links and the link trigger; and the 300-link and 100-version limits
/// of a merged video.
/// </summary>
public sealed class M3MergeIntegrationTests(PostgresFixture postgres)
{
    private const string Merges = "/api/web/review/merges";

    private static async Task<JsonObject> MergeAsync(MemberClient member, string survivorId, string retiredId, object? choices = null)
    {
        var preview = await member.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId, retiredId, choices });
        Assert.True(preview["previewToken"] is not null, preview.ToJsonString());
        return await M2Scenario.ReadCreatedAsync<JsonObject>(await member.SendAsync(HttpMethod.Post, Merges, new
        {
            survivorId,
            retiredId,
            choices,
            reason = "Both records describe the same work.",
            previewToken = preview["previewToken"]!.GetValue<string>(),
        }));
    }

    private static Task<long> CountAsync(TestShare share, string sql) => ArchiveScenario.CountAsync(share, sql);

    private static Task<string?> ClosedAsync(TestShare share, Guid submission) =>
        DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status || '|' || closed_reason FROM submissions WHERE id = '{submission}'");

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task A_merge_closes_requests_on_the_retired_video_and_keeps_its_reports_blocks_and_reserved_hashes_decidable()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "video", new { title = "Tidal clock" }),
            M2Scenario.Create("r", "video", new { title = "The tidal clock" }),
            M2Scenario.Create("x", "video", new { title = "Lantern room" }),
            M2Scenario.Create("o", "video", new { title = "Fog bell" }));
        var (s, r, x) = (ids["s"], ids["r"], ids["x"]);
        var (reservedHash, reportedHash, blockedHash, otherHash) = (HashScenario.Hash(610), HashScenario.Hash(611), HashScenario.Hash(612), HashScenario.Hash(613));
        await world.Carla.AddVersionAsync(x, reservedHash);
        var reported = await world.Carla.AddVersionAsync(r, reportedHash);
        var blocked = await world.Carla.AddVersionAsync(r, blockedHash);
        await world.Carla.AddVersionAsync(r, otherHash);
        await moderator.ArchiveAsync(x, "Archived while the print is checked.");

        // Open work that involves the retired video: a reassignment request that targets it, an archival request for
        // it, a match report on one of its versions with a suggestion naming it, and a block on another of its hashes.
        var reassignment = await world.Cleo.RequestReassignmentAsync(reservedHash, r, "The reserved file is this film.");
        var archival = await world.Carla.RequestArchivalAsync(r, "Duplicate of the tidal clock.");
        var report = await world.Cleo.ReportAsync(r, reported, "This file is the other cut.", ids["o"]);
        await world.Cleo.ReportAsync(r, blocked, "Known collision.");
        await moderator.DecideAsync(await HashScenario.LiveAssociationAsync(share, blockedHash), new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        var reportedAssociation = await HashScenario.LiveAssociationAsync(share, reportedHash);

        var preview = await moderator.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId = s, retiredId = r });
        Assert.Equal(2, preview["closingSubmissions"]!.GetValue<int>());
        var result = await MergeAsync(moderator, s, r);
        Assert.Equal(new[] { archival, reassignment }.Select(g => g.ToString("D")).Order(StringComparer.Ordinal),
            result["closedSubmissionIds"]!.AsArray().Select(i => i!.GetValue<string>()).Order(StringComparer.Ordinal));

        // Both requests closed with a notice to their authors; neither became a request about the survivor.
        Assert.Equal("closed|record_merged", await ClosedAsync(share, reassignment));
        Assert.Equal("closed|record_merged", await ClosedAsync(share, archival));
        Assert.Single(await world.Cleo.NoticesAsync("submission_closed", reassignment));
        Assert.Single(await world.Carla.NoticesAsync("submission_closed", archival));
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM request_claims"));
        Assert.Equal("published", await HashScenario.RecordStateAsync(share, s));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_archivals WHERE record_id = '{s}'"));

        // The reserved hash stays reserved on the archived video, and a new reassignment request can name the survivor.
        Assert.Equal(x, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{reservedHash}' AND state = 'live'"));
        Assert.False(await HashScenario.ResolvesAsync(api, reservedHash));
        var renewed = await world.Cleo.RequestReassignmentAsync(reservedHash, s, "The reserved file is this film.");
        await world.Admin.ApproveAsync(renewed, 1);
        Assert.Equal(s, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{reservedHash}' AND state = 'live'"));

        // The open report moved with its association and is decided on the survivor; the block stays in effect.
        Assert.Equal("open", await HashScenario.ReportStatusAsync(share, report));
        Assert.Equal(s, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE id = {reportedAssociation}"));
        var own = await world.Cleo.GetAsync<JsonObject>($"/api/web/match-reports/{report}");
        Assert.Equal((s, "Tidal clock"), (own["videoId"]!.GetValue<string>(), own["videoTitle"]!.GetValue<string>()));
        var screen = await moderator.ReportedMatchAsync(reportedAssociation);
        Assert.Equal((s, "published"), (screen["video"]!["id"]!.GetValue<string>(), screen["video"]!["state"]!.GetValue<string>()));
        await moderator.DecideAsync(reportedAssociation, new { decision = "dismiss", reason = "The file is the same cut.", expectArchival = false });
        Assert.Equal("dismissed", await HashScenario.ReportStatusAsync(share, report));
        Assert.False(await HashScenario.ResolvesAsync(api, blockedHash));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM hash_blocks WHERE hash = '{blockedHash}' AND lifted_at IS NULL"));
        Assert.Equal(HttpStatusCode.Conflict, (await world.Carla.AddVersionAsync(s, new { oshash = blockedHash })).Status);
        Assert.True(await HashScenario.ResolvesAsync(api, otherHash));
    }

    [Fact]
    [Trait("Case", "M3-13")]
    [Trait("Case", "M3-10")]
    public async Task A_reactivation_request_whose_record_links_the_retired_record_resolves_to_the_survivor()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("p1", "person", new { name = "Odile Marsh" }),
            M2Scenario.Create("p2", "person", new { name = "Odile Mars" }),
            M2Scenario.Create("gone", "studio", new { name = "Short-lived Films" }),
            M2Scenario.Create("y", "video", new { title = "Salt road", studioIds = new[] { "gone" } }),
            M2Scenario.Create("z", "video", new { title = "Salt marsh", credits = new[] { new { personId = "p2", role = "Director" } } }));
        var (p1, p2, gone, y, z) = (ids["p1"], ids["p2"], ids["gone"], ids["y"], ids["z"]);

        // y links a studio that archive retention deletes while y stays archived without limit; its link row remains.
        await world.Admin.ArchiveAsync(y, "Archived until the credits are checked.");
        await world.Admin.SetRetentionDaysAsync(30);
        await world.Admin.ArchiveAsync(gone, "The studio only made archived films.");
        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Carla, world.Cleo, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal(("deleted", "archived"), (await HashScenario.RecordStateAsync(share, gone), await HashScenario.RecordStateAsync(share, y)));
        Assert.Equal(1L, await CountAsync(share, $"SELECT count(*) FROM record_links WHERE record_id = '{y}' AND target_id = '{gone}'"));

        // Reactivating y with the link to the deleted studio is refused; Carla asks to reactivate it without that link
        // and with a credit of the duplicate person. z is archived too and only links the person.
        await world.Admin.ArchiveAsync(z, "Archived as incomplete.");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await world.Admin.TryReactivateAsync(y)).StatusCode);
        var reactivation = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(y, "video", 1,
            new { title = "Salt road", credits = new[] { new { personId = p2, role = "Actor" } } }));

        // The merge repoints the archived record that links the person with a merge revision. y only links it through
        // the request, so the request's lock on y is not in the way (a lock on a record the merge rewrites would be).
        var result = await MergeAsync(world.Admin, p1, p2);
        Assert.Equal(new[] { z }, result["repointedRecordIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal("merge", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT kind FROM record_revisions WHERE record_id = '{z}' ORDER BY revision DESC LIMIT 1"));
        Assert.Equal(0L, await CountAsync(share, $"SELECT count(*) FROM record_links WHERE target_id = '{p2}'"));
        Assert.StartsWith("pending/", await ReviewScenario.SubmissionStateAsync(share, reactivation), StringComparison.Ordinal);
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);

        // The request still applies: approval reactivates y linked to the survivor.
        await world.Admin.ApproveAsync(reactivation, 1);
        var record = await world.Reader.RecordAsync(y);
        Assert.Equal($$"""[{"role":"Actor","personId":"{{p1}}"}]""", record["credits"]!.ToJsonString());
        Assert.Equal("approved", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{reactivation}'"));

        // z's archived links were repointed in place; reactivating it unchanged now links the survivor.
        await world.Admin.ReactivateAsync(z, "Complete now.");
        Assert.Equal($$"""[{"role":"Director","personId":"{{p1}}"}]""", (await world.Reader.RecordAsync(z))["credits"]!.ToJsonString());
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_links l JOIN records r ON r.id = l.target_id JOIN records s ON s.id = l.record_id WHERE s.state = 'published' AND r.state <> 'published'"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-10")]
    [Trait("Case", "M3-11")]
    public async Task An_archived_record_that_links_a_deleted_record_is_merged_and_reactivated_only_without_that_link()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("gone", "studio", new { name = "Brief Pictures" }),
            M2Scenario.Create("t1", "tag", new { name = "Lighthouses" }),
            M2Scenario.Create("t2", "tag", new { name = "Beacons" }),
            M2Scenario.Create("v", "video", new { title = "Beacon", studioIds = new[] { "gone" }, tagIds = new[] { "t2" } }));
        var (gone, t1, t2, v) = (ids["gone"], ids["t1"], ids["t2"], ids["v"]);

        // The studio's only incoming link comes from an archived video, so it can be archived; retention then deletes it.
        Assert.Equal("record_referenced", (await ArchiveScenario.ExpectAsync(world.Admin.TryArchiveAsync(gone), HttpStatusCode.Conflict)).Code);
        await world.Admin.ArchiveAsync(v, "Archived until the studio is verified.");
        await world.Admin.SetRetentionDaysAsync(30);
        await world.Admin.ArchiveAsync(gone, "Only archived films use it.");
        await share.AdvanceAsync(TimeSpan.FromDays(31), world.Admin, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal(("deleted", "archived"), (await HashScenario.RecordStateAsync(share, gone), await HashScenario.RecordStateAsync(share, v)));

        // A merge of the tag the archived video links repoints that link and leaves the stale studio link alone.
        await MergeAsync(world.Admin, t1, t2);
        Assert.Equal((1L, 0L, 1L), (await CountAsync(share, $"SELECT count(*) FROM record_links WHERE record_id = '{v}' AND target_id = '{t1}'"),
            await CountAsync(share, $"SELECT count(*) FROM record_links WHERE target_id = '{t2}'"),
            await CountAsync(share, $"SELECT count(*) FROM record_links WHERE record_id = '{v}' AND target_id = '{gone}'")));
        Assert.Equal($"[\"{t1}\"]", (await world.Admin.ArchiveDetailAsync(v))["document"]!["tagIds"]!.ToJsonString());

        // The deleted studio cannot come back with the video: reactivation keeping the link is refused at the field.
        var refused = await ArchiveScenario.ExpectAsync(world.Admin.TryReactivateAsync(v), HttpStatusCode.UnprocessableEntity);
        Assert.Contains(refused.Fields!, f => f.Field.EndsWith("studioIds[0]", StringComparison.Ordinal));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, v));
        await world.Admin.ReactivateAsync(v, "Studio removed; the film is verified.", document: new { title = "Beacon", tagIds = new[] { t1 } });
        Assert.Equal($"[\"{t1}\"]", (await world.Reader.RecordAsync(v))["tagIds"]!.ToJsonString());
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_links l JOIN records r ON r.id = l.target_id WHERE r.state IN ('retired', 'deleted')"));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M3-13")]
    public async Task A_merge_beyond_300_links_or_100_versions_is_refused_and_one_at_both_limits_is_applied()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tags = new List<string>();
        for (var batch = 0; batch < 4; batch++)
        {
            var created = await world.Admin.PublishDirectlyAsync([.. Enumerable.Range(0, 76).Select(i => M2Scenario.Create($"t{i}", "tag", new { name = $"Tag {batch:D1}-{i:D3}" }, "A separate tag."))]);
            tags.AddRange(Enumerable.Range(0, 76).Select(i => created[$"t{i}"]));
        }
        // 151 + 150 distinct tags: 301 links together.
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Census of tags", tagIds = tags.Take(151).ToArray() }),
            M2Scenario.Create("b", "video", new { title = "Census of tags (copy)", tagIds = tags.Skip(151).Take(150).ToArray() }, "A duplicate on purpose."));
        var (a, b) = (ids["a"], ids["b"]);

        // 51 + 50 file versions: 101 together.
        var aVersions = new List<string>();
        for (var i = 0; i < 51; i++)
        {
            aVersions.Add(await world.Carla.AddVersionAsync(a, HashScenario.Hash(400 + i)));
        }
        for (var i = 0; i < 50; i++)
        {
            await world.Carla.AddVersionAsync(b, HashScenario.Hash(500 + i));
        }

        var refused = await world.Admin.PostAsync<JsonObject>($"{Merges}/preview", new { survivorId = a, retiredId = b });
        Assert.Contains(refused["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "too_many_links");
        Assert.Contains(refused["errors"]!.AsArray(), e => e!["code"]!.GetValue<string>() == "version_limit_reached");
        Assert.Null(refused["previewToken"]);
        Assert.Equal(0L, await CountAsync(share, "SELECT count(*) FROM record_merges"));

        // One link and one version fewer fit exactly, and the merged video keeps all 300 links and 100 versions.
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(b, "video", 1, new { title = "Census of tags (copy)", tagIds = tags.Skip(151).Take(149).ToArray() }));
        await world.Admin.RemoveVersionDirectlyAsync(a, aVersions[0], expectArchival: false);
        await MergeAsync(world.Admin, a, b);
        Assert.Equal(300, (await world.Reader.RecordAsync(a))["tagIds"]!.AsArray().Count);
        Assert.Equal(100, (await world.Reader.VisibleVersionsAsync(a))!.Count);
        Assert.Equal("retired", await HashScenario.RecordStateAsync(share, b));
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }
}
