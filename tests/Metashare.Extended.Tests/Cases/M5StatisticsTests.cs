using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M5-09: community totals equal the published catalog in every record state; the administration charts cover 7, 30,
/// and 365 days on the fixture clock; one batch of 80 matches and 20 misses adds one request, 100 checks, and an 80
/// percent hit rate; failed checks stay out of the denominator; and the dashboard is for Administrators only.
/// </summary>
public sealed class M5StatisticsTests(PostgresFixture postgres)
{
    private const string Statistics = "/api/web/statistics/community";

    private static string Dashboard(int range) => $"/api/web/admin/dashboard?range={range}";

    [Fact]
    [Trait("Case", "M5-09")]
    public async Task Community_totals_equal_the_published_catalog_in_every_record_state()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var empty = await world.Reader.GetAsync<JsonObject>(Statistics);
        Assert.False(empty["published"]!.GetValue<bool>());
        Assert.Equal(0, Total(empty, "videos"));

        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Alpha harbor" }),
            M2Scenario.Create("v2", "video", new { title = "Bravo lighthouse" }),
            M2Scenario.Create("v3", "video", new { title = "Charlie quay" }),
            M2Scenario.Create("v4", "video", new { title = "Delta pier" }),
            M2Scenario.Create("v5", "video", new { title = "Echo dune" }),
            M2Scenario.Create("p1", "person", new { name = "Ada Lindqvist" }),
            M2Scenario.Create("p2", "person", new { name = "Bea Marchetti" }, explanation: "A different person."),
            M2Scenario.Create("s", "studio", new { name = "North Pier" }),
            M2Scenario.Create("c", "category", new { name = "Drama" }),
            M2Scenario.Create("g", "genre", new { name = "Noir" }),
            M2Scenario.Create("t", "tag", new { name = "Harbors" }),
            M2Scenario.Create("src", "source", new { name = "Signal archive" }));
        await admin.AddVersionAsync(ids["v1"], HashScenario.Hash(901));
        await admin.AddVersionAsync(ids["v1"], HashScenario.Hash(902));
        await admin.AddVersionAsync(ids["v2"], HashScenario.Hash(903));
        await admin.AddVersionAsync(ids["v3"], HashScenario.Hash(904));
        await admin.AddVersionAsync(ids["v4"], HashScenario.Hash(905));
        await admin.AddVersionAsync(ids["v5"], HashScenario.Hash(906));

        // Unpublished work: a pending proposal and a private draft.
        await world.Carla.SubmitForReviewAsync(M2Scenario.Create("pending", "video", new { title = "Foxtrot marsh" }));
        await world.Cleo.CreateDraftAsync(M2Scenario.Create("draft", "video", new { title = "Golf meadow" }));

        // Archived: v3 by a moderator. Deleted: v5 after its archive retention. Withheld: v4 after a content report.
        // Retired: p2 merged into p1.
        await admin.ArchiveAsync(ids["v3"]);
        await admin.SetRetentionDaysAsync(1);
        await admin.ArchiveAsync(ids["v5"]);
        await admin.DecideAsync((await world.Cleo.ReportRecordAsync(ids["v4"])).Str("subjectKey"), "hide", "Spam entry.");
        var preview = await admin.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = ids["p1"], retiredId = ids["p2"] });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await admin.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = ids["p1"],
            retiredId = ids["p2"],
            reason = "Both records describe the same person.",
            previewToken = preview["previewToken"]!.GetValue<string>(),
        }));
        await share.AdvanceAsync(TimeSpan.FromDays(2), admin, world.Carla, world.Cleo, world.Reader);
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, ids["v5"]));
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["v3"]));
        Assert.Equal("retired", await HashScenario.RecordStateAsync(share, ids["p2"]));

        // A member awaiting deletion no longer counts.
        await world.Reader.RequestDeletionAsync();

        var statistics = await world.Carla.GetAsync<JsonObject>(Statistics);
        Assert.True(statistics["published"]!.GetValue<bool>());
        var expected = new Dictionary<string, int>
        {
            ["videos"] = 2,
            ["versions"] = 3,
            ["hashes"] = 3,
            ["people"] = 1,
            ["studios"] = 1,
            ["categories"] = 1,
            ["genres"] = 1,
            ["tags"] = 1,
            ["sources"] = 1,
            ["members"] = 3,
        };
        foreach (var (key, value) in expected)
        {
            Assert.True(value == Total(statistics, key), $"{key}: expected {value}, got {Total(statistics, key)}");
        }

        // The totals equal the published catalog as members browse it.
        foreach (var (collection, key) in new[] { ("videos", "videos"), ("people", "people"), ("studios", "studios"), ("categories", "categories"), ("genres", "genres"), ("tags", "tags"), ("sources", "sources") })
        {
            var page = await world.Carla.GetAsync<JsonObject>($"/api/web/catalog/{collection}?pageSize=100");
            Assert.Equal(Total(statistics, key), page["total"]!.GetValue<int>());
        }
        var videos = await world.Carla.GetAsync<JsonObject>("/api/web/catalog/videos?pageSize=100");
        Assert.Equal(Total(statistics, "versions"), videos["items"]!.AsArray().Sum(v => v!["versionCount"]!.GetValue<int>()));
        // OSHashes: the distinct hashes of the versions members can see on the published videos.
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var video in videos["items"]!.AsArray())
        {
            foreach (var version in await world.Carla.VisibleVersionsAsync(video!["id"]!.GetValue<string>()) ?? [])
            {
                hashes.Add(version.Oshash);
            }
        }
        Assert.Equal(Total(statistics, "hashes"), hashes.Count);
        // Members: the active and suspended accounts in the Administrators' member list.
        var active = (await admin.GetAsync<JsonObject>("/api/web/admin/members?status=active"))["total"]!.GetValue<int>();
        var suspended = (await admin.GetAsync<JsonObject>("/api/web/admin/members?status=suspended"))["total"]!.GetValue<int>();
        Assert.Equal(Total(statistics, "members"), active + suspended);

        // The home page and the public landing page use the same totals.
        var home = await world.Carla.GetAsync<JsonObject>("/api/web/home");
        foreach (var key in new[] { "videos", "versions", "people", "studios", "categories", "genres", "tags", "sources", "members" })
        {
            Assert.Equal(Total(statistics, key), home["totals"]![key]!.GetValue<int>());
        }
        await admin.UpdateSettingsAsync(new JsonObject { ["landing.counts"] = new JsonArray("videos", "people", "studios", "members") });
        var landing = (await share.NewMember().GetAsync<JsonObject>("/api/web/bootstrap"))["landing"]!["counts"]!;
        Assert.Equal(2, landing["videos"]!.GetValue<int>());
        Assert.Equal(1, landing["people"]!.GetValue<int>());
        Assert.Equal(3, landing["members"]!.GetValue<int>());

        // The statistics require a signed-in member.
        Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().SendAsync(HttpMethod.Get, Statistics)).StatusCode);
    }

    [Fact]
    [Trait("Case", "M5-09")]
    public async Task Only_Administrators_read_the_dashboard_and_only_for_7_30_or_365_days()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var moderator = await share.AddModeratorAsync(world.Admin, "mona");
        foreach (var member in new[] { world.Reader, world.Carla, moderator })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await member.SendAsync(HttpMethod.Get, Dashboard(30))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await share.NewMember().SendAsync(HttpMethod.Get, Dashboard(30))).StatusCode);
        // An Administrator's API key reaches no web route.
        using (var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Library")).Secret))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("web/admin/dashboard?range=30")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync("v1/admin/dashboard")).StatusCode);
        }
        foreach (var range in new[] { 0, 1, 14, 90, 366 })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await world.Admin.SendAsync(HttpMethod.Get, Dashboard(range))).StatusCode);
        }
        var defaulted = await world.Admin.GetAsync<JsonObject>("/api/web/admin/dashboard");
        Assert.Equal(30, defaulted["range"]!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "M5-09")]
    public async Task One_batch_of_80_matches_and_20_misses_adds_one_request_100_checks_and_an_80_percent_hit_rate()
    {
        var logs = new LogCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = logs.Install });
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var videos = new List<string>();
        for (var start = 0; start < 80; start += 20)
        {
            var batch = Enumerable.Range(start, 20)
                .Select(i => M2Scenario.Create($"v{i}", "video", new { title = $"Harbor recording {i:D3}" }, explanation: "Another recording."))
                .ToArray();
            var created = await admin.PublishDirectlyAsync(batch);
            videos.AddRange(Enumerable.Range(start, 20).Select(i => created[$"v{i}"]));
        }
        var known = Enumerable.Range(0, 80).Select(i => HashScenario.Hash(2000 + i)).ToArray();
        for (var i = 0; i < 80; i++)
        {
            await admin.AddVersionAsync(videos[i], known[i]);
        }
        var unknown = Enumerable.Range(0, 20).Select(_ => PacanidoFixture.NewUnknownOsHash()).ToArray();
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);

        var before = Today(await admin.GetAsync<JsonObject>(Dashboard(7)));
        var items = known.Select((hash, i) => new { id = i, hashes = new { oshash = hash } })
            .Concat(unknown.Select((hash, i) => new { id = 80 + i, hashes = new { oshash = hash } }));
        using (var response = await api.PostAsJsonAsync("v1/lookup/batch", new { items }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var results = (await response.Content.ReadFromJsonAsync<JsonObject>())!["results"]!.AsArray();
            Assert.Equal(80, results.Count(r => r!["status"]!.GetValue<string>() == "match"));
            Assert.Equal(20, results.Count(r => r!["status"]!.GetValue<string>() == "missing"));
        }
        var dashboard = await admin.GetAsync<JsonObject>(Dashboard(7));
        var after = Today(dashboard);
        Assert.Equal(1, Delta(before, after, "apiRequests"));
        Assert.Equal(1, Delta(before, after, "sourceRequests"));
        Assert.Equal(100, Delta(before, after, "hashChecks"));
        Assert.Equal(80, Delta(before, after, "matches"));
        Assert.Equal(20, Delta(before, after, "misses"));
        Assert.Equal(0.8, dashboard["api"]!["hitRate"]!.GetValue<double>(), 6);
        Assert.Equal(100L, dashboard["api"]!["hashChecks"]!.GetValue<long>());
        Assert.Equal(0L, dashboard["api"]!["failedChecks"]!.GetValue<long>());

        // A failed request counts as a request, and its checks as checks, but changes neither matches nor misses: the
        // lookup query times out behind a lock, so the batch answers retry and the single lookup 503.
        await ExecuteAsync(share.Database.ConnectionString, $"ALTER DATABASE \"{share.Database.Name}\" SET lock_timeout = '300ms'");
        share.Services.GetRequiredService<NpgsqlDataSource>().Clear();
        await using (var holder = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await holder.OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var lockCommand = new NpgsqlCommand("LOCK TABLE hash_associations IN ACCESS EXCLUSIVE MODE", holder, transaction))
            {
                await lockCommand.ExecuteNonQueryAsync();
            }
            using var failedBatch = await api.PostAsJsonAsync("v1/lookup/batch", new { items = new[] { new { id = 0, hashes = new { oshash = known[0] } }, new { id = 1, hashes = new { oshash = unknown[0] } } } });
            Assert.Equal("{\"results\":[{\"id\":0,\"status\":\"retry\"},{\"id\":1,\"status\":\"retry\"}]}", await failedBatch.Content.ReadAsStringAsync());
            var failedSingle = await SourceApi.PostRawAsync(api, "v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknown[1]}\"}}}}");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedSingle.Status);
            await transaction.RollbackAsync();
        }
        await ExecuteAsync(share.Database.ConnectionString, $"ALTER DATABASE \"{share.Database.Name}\" RESET lock_timeout");
        share.Services.GetRequiredService<NpgsqlDataSource>().Clear();
        // A malformed request is a request without checks.
        Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, "v1/lookup/batch", "{\"items\":")).Status);

        var failed = await admin.GetAsync<JsonObject>(Dashboard(7));
        var afterFailures = Today(failed);
        Assert.Equal(3, Delta(after, afterFailures, "apiRequests"));
        Assert.Equal(3, Delta(after, afterFailures, "hashChecks"));
        Assert.Equal(0, Delta(after, afterFailures, "matches"));
        Assert.Equal(0, Delta(after, afterFailures, "misses"));
        Assert.Equal(0.8, failed["api"]!["hitRate"]!.GetValue<double>(), 6);
        Assert.Equal(3L, failed["api"]!["failedChecks"]!.GetValue<long>());

        // A Contribution API request is an API request without hash checks.
        using (var contribution = share.NewApiClient((await world.Carla.CreateApiKeyAsync("Editor", "read", "contribute")).Secret))
        {
            using var response = await contribution.GetAsync("contributions/v1/capabilities");
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
        }
        var withContribution = Today(await admin.GetAsync<JsonObject>(Dashboard(7)));
        Assert.Equal(1, Delta(afterFailures, withContribution, "apiRequests"));
        Assert.Equal(1, Delta(afterFailures, withContribution, "contributionRequests"));
        Assert.Equal(0, Delta(afterFailures, withContribution, "hashChecks"));

        // No table, log line, or statistics response keeps an unknown hash, and no lookup history exists.
        var surfaces = new Dictionary<string, string>
        {
            ["log"] = logs.Text,
            ["dashboard"] = failed.ToJsonString(),
            ["statistics"] = (await world.Reader.GetAsync<JsonObject>(Statistics)).ToJsonString(),
            ["audit log"] = (await admin.GetAsync<JsonObject>("/api/web/admin/audit?limit=200")).ToJsonString(),
        };
        foreach (var (table, rows) in await StateInspection.DumpTablesAsync(share.Database))
        {
            surfaces[$"table {table}"] = rows;
        }
        Assert.Contains("table api_usage_totals_daily", surfaces.Keys);
        Assert.Contains("table community_statistics_daily", surfaces.Keys);
        foreach (var (surface, text) in surfaces)
        {
            foreach (var hash in unknown)
            {
                Assert.False(text.Contains(hash, StringComparison.OrdinalIgnoreCase), $"An unknown lookup hash appeared in the {surface}.");
            }
        }
        // Known hashes appear only in the catalog's own tables and in the hash index journal, which holds published
        // hashes alone (decision record 0049): checked over every table, not a chosen few.
        var holding = surfaces.Where(s => s.Key.StartsWith("table ", StringComparison.Ordinal)
                && known.Any(hash => s.Value.Contains(hash, StringComparison.OrdinalIgnoreCase)))
            .Select(s => s.Key["table ".Length..]).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["hash_associations", "hash_index_items"], holding);
    }

    [Fact]
    [Trait("Case", "M5-09")]
    public async Task Charts_cover_7_30_and_365_days_and_survive_downtime_on_the_fixture_clock()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var founder = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(founder, "reader", "rhea");
        var admin = founder;
        var setupDay = DateOnly.FromDateTime(share.Clock.GetUtcNow().UtcDateTime);
        var first = await admin.PublishDirectlyAsync(M2Scenario.Create("v1", "video", new { title = "First harbor" }));
        await admin.AddVersionAsync(first["v1"], HashScenario.Hash(3001));
        using (var api = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret))
        {
            Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, HashScenario.Hash(3001))).Status);
        }
        await reader.GetAsync<JsonObject>(Statistics);

        // Day 0: registrations, active members, one request with one match; the catalog shows the live total today.
        var day0 = await admin.GetAsync<JsonObject>(Dashboard(7));
        var today0 = Today(day0);
        Assert.Equal(2, today0["registrations"]!.GetValue<int>());
        Assert.Equal(2, today0["activeMembers"]!.GetValue<int>());
        Assert.Equal(1, today0["apiRequests"]!.GetValue<int>());
        Assert.Equal(1, today0["matches"]!.GetValue<int>());
        Assert.Equal(1, today0["videos"]!.GetValue<int>());

        // The share is down for two days. After the restart the missed snapshot fills both days exactly.
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RestartAsync();
        await share.RunDueActionsAsync();
        admin = share.NewMember();
        await admin.SignInAsync(founder.Username);
        await admin.PublishDirectlyAsync(
            M2Scenario.Create("v2", "video", new { title = "Second harbor" }),
            M2Scenario.Create("v3", "video", new { title = "Third harbor" }));

        // 40 more days with the daily snapshot running.
        for (var i = 0; i < 40; i++)
        {
            share.Clock.Advance(TimeSpan.FromDays(1));
            await share.RunDueActionsAsync();
        }
        await admin.SignInAsync(admin.Username);
        var today = DateOnly.FromDateTime(share.Clock.GetUtcNow().UtcDateTime);

        foreach (var range in new[] { 7, 30, 365 })
        {
            var dashboard = await admin.GetAsync<JsonObject>(Dashboard(range));
            var days = dashboard["days"]!.AsArray();
            Assert.Equal(range, dashboard["range"]!.GetValue<int>());
            Assert.Equal(range, days.Count);
            Assert.Equal(today.AddDays(1 - range), DateOnly.Parse(days[0]!["day"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(today, DateOnly.Parse(days[^1]!["day"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(3, days[^1]!["videos"]!.GetValue<int>());
            Assert.Equal(3, dashboard["catalog"]!["current"]!["videos"]!.GetValue<int>());
        }

        var year = await admin.GetAsync<JsonObject>(Dashboard(365));
        var byDay = year["days"]!.AsArray().ToDictionary(d => DateOnly.Parse(d!["day"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture), d => d!);
        // Before setup there is no snapshot; the setup day and the day of downtime hold one video, later days three.
        Assert.Null(byDay[setupDay.AddDays(-1)]["videos"]);
        Assert.Equal(1, byDay[setupDay]["videos"]!.GetValue<int>());
        Assert.Equal(1, byDay[setupDay.AddDays(1)]["videos"]!.GetValue<int>());
        Assert.Equal(3, byDay[setupDay.AddDays(2)]["videos"]!.GetValue<int>());
        Assert.Equal(2, byDay[setupDay]["registrations"]!.GetValue<int>());
        Assert.Equal(1, byDay[setupDay]["apiRequests"]!.GetValue<int>());
        Assert.Equal(2, year["catalog"]!["registrations"]!.GetValue<int>());
        Assert.Equal(1L, year["api"]!["requests"]!.GetValue<long>());
        Assert.Equal(1.0, year["api"]!["hitRate"]!.GetValue<double>());
        // The 7- and 30-day ranges no longer include the setup day's lookup.
        foreach (var range in new[] { 7, 30 })
        {
            var dashboard = await admin.GetAsync<JsonObject>(Dashboard(range));
            Assert.Equal(0L, dashboard["api"]!["requests"]!.GetValue<long>());
            Assert.Null(dashboard["api"]!["hitRate"]);
            Assert.Equal(0, dashboard["catalog"]!["registrations"]!.GetValue<int>());
        }

        // Exactly one snapshot run stays pending, and rows older than 400 days are removed.
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM scheduled_actions WHERE kind = 'statistics_snapshot' AND state = 'pending'"));
        share.Clock.Advance(TimeSpan.FromDays(400));
        await share.RunDueActionsAsync();
        var later = DateOnly.FromDateTime(share.Clock.GetUtcNow().UtcDateTime);
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM community_statistics_daily WHERE day < '{later.AddDays(-400):yyyy-MM-dd}'::date"));
        Assert.True(await ArchiveScenario.CountAsync(share, $"SELECT count(*) FROM community_statistics_daily WHERE day = '{later.AddDays(-1):yyyy-MM-dd}'::date AND videos = 3") == 1);
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM api_usage_totals_daily"));
    }

    [Fact]
    [Trait("Case", "M5-09")]
    public async Task The_dashboard_reports_backlog_storage_health_and_background_tasks_with_links()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Carla.SubmitForReviewAsync(M2Scenario.Create("pending", "video", new { title = "Foxtrot marsh" }));
        var ids = await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dusk" }));
        await world.Reader.ReportRecordAsync(ids["v"]);

        var dashboard = await world.Admin.GetAsync<JsonObject>(Dashboard(30));
        Assert.Equal(1, dashboard["backlog"]!["submissions"]!.GetValue<int>());
        Assert.Equal(1, dashboard["backlog"]!["contentReports"]!.GetValue<int>());
        Assert.Equal(0, dashboard["backlog"]!["matchReports"]!.GetValue<int>());
        Assert.True(dashboard["storage"]!["databaseBytes"]!.GetValue<long>() > 0);
        var health = dashboard["health"]!.AsArray().ToDictionary(h => h!["key"]!.GetValue<string>(), h => h!);
        Assert.Equal(["background_tasks", "email", "object_storage"], health.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("off", health["object_storage"]["state"]!.GetValue<string>());
        Assert.Equal("/admin/storage", health["object_storage"]["link"]!.GetValue<string>());
        Assert.Equal("off", health["email"]["state"]!.GetValue<string>());
        Assert.Equal("/admin/settings/email", health["email"]["link"]!.GetValue<string>());
        Assert.Equal(("ok", "/admin#tasks"), (health["background_tasks"]["state"]!.GetValue<string>(), health["background_tasks"]["link"]!.GetValue<string>()));

        // A failing scheduled task shows as failing with its kind and exception type, never its payload.
        await M2Scenario.ExecuteAsync(share.Database, """
            INSERT INTO scheduled_actions (kind, subject_id, due_at, attempts, last_error, created_at, payload)
            VALUES ('statistics_probe', 'probe', now() + interval '1 day', 3, 'TimeoutException', now(), '{"secret":"payload-value"}')
            """);
        var failing = await world.Admin.GetAsync<JsonObject>(Dashboard(30));
        var tasks = failing["health"]!.AsArray().Single(h => h!["key"]!.GetValue<string>() == "background_tasks")!;
        Assert.Equal("failing", tasks["state"]!.GetValue<string>());
        var failure = Assert.Single(failing["tasks"]!["failures"]!.AsArray())!;
        Assert.Equal("statistics_probe", failure["kind"]!.GetValue<string>());
        Assert.Equal("TimeoutException", failure["lastError"]!.GetValue<string>());
        Assert.DoesNotContain("payload-value", failing.ToJsonString(), StringComparison.Ordinal);
    }

    private static int Total(JsonObject statistics, string key) => statistics["totals"]![key]!.GetValue<int>();

    private static JsonNode Today(JsonObject dashboard) => dashboard["days"]!.AsArray()[^1]!;

    private static long Delta(JsonNode before, JsonNode after, string key) => after[key]!.GetValue<long>() - before[key]!.GetValue<long>();

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
