using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The match report queue and the content report queue page through every open entry in PostgreSQL instead of stopping
/// at 500 (reconciliation, other findings), with the permission checked first; and content report reviews credit the
/// reporter, the deciding reviewer, and audit log actors with their role while community profiles are off (vision 484).
/// </summary>
public sealed class Round2ReportQueueTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-07")]
    public async Task The_match_report_queue_pages_past_500_reported_associations()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Harbor lights" })))["a"];
        var version = await world.Carla.AddVersionAsync(video, HashScenario.Hash(40));
        await world.Cleo.ReportAsync(video, version, "This file is the trailer, not the film.");
        var first = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(40));

        // 520 earlier associations of the same version, each with one open report filed before the real one.
        await M2Scenario.ExecuteAsync(share.Database, $"""
            WITH copies AS (
                INSERT INTO hash_associations (algorithm, hash, video_id, version_id, state, supplied_by, supplier_role, created_at, ended_at, ended_kind)
                SELECT a.algorithm, lpad(to_hex(g), 16, '0'), a.video_id, a.version_id, 'removed', a.supplied_by, a.supplier_role,
                       a.created_at - make_interval(days => g), a.created_at, 'removed'
                FROM hash_associations a, generate_series(1, 520) g WHERE a.id = {first}
                RETURNING id, created_at)
            INSERT INTO hash_reports (id, association_id, reporter_id, explanation, status, created_at, updated_at)
            SELECT gen_random_uuid(), c.id, r.reporter_id, r.explanation, 'open', c.created_at, c.created_at
            FROM copies c, hash_reports r WHERE r.association_id = {first};
            """);

        var page = await world.Admin.GetAsync<JsonObject>("/api/web/review/match-reports?pageSize=100&page=6");
        Assert.Equal((521, 6, 100), (page["total"]!.GetValue<int>(), page["page"]!.GetValue<int>(), page["pageSize"]!.GetValue<int>()));
        // The newest report is the last of 521, beyond the old cap of 500.
        var items = page["items"]!.AsArray();
        Assert.Equal(21, items.Count);
        Assert.Equal(first, items[^1]!["associationId"]!.GetValue<long>());
        var defaults = await world.Admin.GetAsync<JsonObject>("/api/web/review/match-reports");
        Assert.Equal((50, 521), (defaults["items"]!.AsArray().Count, defaults["total"]!.GetValue<int>()));

        var cursor = Uri.EscapeDataString(defaults["nextCursor"]!.GetValue<string>());
        var more = await world.Admin.GetAsync<JsonObject>($"/api/web/review/match-reports?cursor={cursor}&pageSize=20");
        Assert.Equal(20, more["items"]!.AsArray().Count);
        Assert.True(more["items"]![0]!["firstReportedAt"]!.GetValue<DateTimeOffset>() > defaults["items"]![49]!["firstReportedAt"]!.GetValue<DateTimeOffset>());
        // The permission comes before the paging: a contributor learns nothing, also from an invalid page size.
        await world.Carla.FailAsync(HttpMethod.Get, "/api/web/review/match-reports?pageSize=0", null, HttpStatusCode.Forbidden);
        Assert.Equal("pageSize", (await world.Admin.FailAsync(HttpMethod.Get, "/api/web/review/match-reports?pageSize=101", null,
            HttpStatusCode.UnprocessableEntity)).Fields![0].Field);
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task The_content_report_queue_pages_past_500_subjects_and_credits_carry_roles()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Harbor lights", description = "Rude words." })))["a"];
        var report = await world.Cleo.ReportFieldAsync(video, "description");
        var key = report["subjectKey"]!.GetValue<string>();

        // 520 older subjects with one open report each.
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO content_reports (id, reporter_id, subject_kind, subject_key, record_id, record_revision, field, explanation, status, created_at, updated_at)
            SELECT gen_random_uuid(), r.reporter_id, r.subject_kind, r.subject_key || ':copy' || g, r.record_id, r.record_revision, r.field, r.explanation,
                   'open', r.created_at - make_interval(days => g), r.created_at - make_interval(days => g)
            FROM content_reports r, generate_series(1, 520) g WHERE r.subject_key = '{key}';
            """);
        var page = await mona.GetAsync<JsonObject>($"{ContentReportScenario.CatalogQueue}?pageSize=100&page=6");
        Assert.Equal((521, 6), (page["total"]!.GetValue<int>(), page["page"]!.GetValue<int>()));
        Assert.Equal(key, page["items"]!.AsArray()[^1]!["subjectKey"]!.GetValue<string>());
        Assert.Equal("Harbor lights", page["items"]!.AsArray()[^1]!["title"]!.GetValue<string>());
        await world.Carla.FailAsync(HttpMethod.Get, $"{ContentReportScenario.CatalogQueue}?pageSize=0", null, HttpStatusCode.Forbidden);
        Assert.Equal("pageSize", (await mona.FailAsync(HttpMethod.Get, $"{ContentReportScenario.CatalogQueue}?pageSize=101", null,
            HttpStatusCode.UnprocessableEntity)).Fields![0].Field);
        var start = await mona.GetAsync<JsonObject>($"{ContentReportScenario.CatalogQueue}?pageSize=20");
        var cursor = Uri.EscapeDataString(start["nextCursor"]!.GetValue<string>());
        var more = await mona.GetAsync<JsonObject>($"{ContentReportScenario.CatalogQueue}?cursor={cursor}&pageSize=20");
        Assert.Equal(20, more["items"]!.AsArray().Count);
        Assert.True(more["items"]![0]!["firstReportedAt"]!.GetValue<DateTimeOffset>() > start["items"]![19]!["firstReportedAt"]!.GetValue<DateTimeOffset>());
        // The profile queue pages the same way.
        await world.Cleo.ReportProfileAsync("carla");
        var profiles = await world.Admin.GetAsync<JsonObject>($"{ContentReportScenario.ProfileQueue}?pageSize=1");
        Assert.Equal((1, "carla"), (profiles["total"]!.GetValue<int>(), profiles["items"]!.AsArray().Single()!["username"]!.GetValue<string>()));

        // With community profiles off, the reporter and the deciding reviewer carry their role like every other credit.
        await world.Admin.SetSettingAsync("profiles.community_enabled", false);
        await mona.DecideAsync(key, "dismiss");
        var detail = await mona.SubjectAsync(key);
        var reporter = detail["reports"]!.AsArray().Single()!["reporter"]!;
        Assert.Equal(("cleo", "contributor"), (reporter["username"]!.GetValue<string>(), reporter["role"]!.GetValue<string>()));
        var decider = detail["decisions"]!.AsArray().Single()!["decidedBy"]!;
        Assert.Equal(("mona", "moderator"), (decider["username"]!.GetValue<string>(), decider["role"]!.GetValue<string>()));
        Assert.Equal(1, detail["totalReports"]!.GetValue<int>());
        // The audit log credits its actors the same way, so the administrator who turned profiles off shows the role.
        var audit = await world.Admin.GetAsync<JsonObject>("/api/web/admin/audit?limit=200");
        var actors = audit["items"]!.AsArray().Select(entry => entry!["actor"]).OfType<JsonNode>()
            .Where(actor => actor["deleted"]?.GetValue<bool>() != true).ToList();
        Assert.NotEmpty(actors);
        Assert.All(actors, actor => Assert.NotNull(actor["role"]));
        Assert.Contains(actors, actor => actor["role"]!.GetValue<string>() == "administrator");
    }
}
