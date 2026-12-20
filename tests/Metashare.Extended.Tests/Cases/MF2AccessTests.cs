using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using static Metashare.Extended.Tests.Infrastructure.IndexApi;

namespace Metashare.Extended.Tests.Cases;

public sealed class MF2AccessTests(PostgresFixture postgres, ITestOutputHelper output)
{
    [Fact]
    [Trait("Case", "MF2-08")]
    public async Task Discovery_registers_both_reads_together_and_neither_accepts_an_extra_member_or_a_key_without_Read()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var confirm = await world.Reader.CreateApiKeyAsync("Confirm only", "confirm");
        foreach (var (key, status) in new[] { ((string?)null, HttpStatusCode.Unauthorized), ("invalid", HttpStatusCode.Unauthorized), (confirm.Secret, HttpStatusCode.Forbidden) })
        {
            using var denied = share.NewApiClient(key);
            foreach (var (route, body) in new (string, object)[] { ("sync", Request(1)), ("video", new { id = "test" }) })
            {
                using var response = await denied.PostAsJsonAsync($"v1/{route}", body);
                Assert.Equal(status, response.StatusCode);
            }
        }
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        var discovery = (await api.GetFromJsonAsync<JsonObject>("v1/capabilities"))!;
        Assert.Equal(["hashLookup", "batchLookup", "catalog", "search", "sync", "videoFetch"],
            discovery["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(["hashIndex"], discovery["syncCollections"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(["oshash"], discovery["hashAlgorithms"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.True((await world.Reader.JsonAsync("/api/web/account/api-keys"))["hashIndexAvailable"]!.GetValue<bool>());
        foreach (var (route, body) in new[]
        {
            ("sync", """{"collection":"videos","limit":1}"""),
            ("sync", """{"collection":"hashIndex","limit":1,"limit":2}"""),
            ("sync", """{"collection":"hashIndex","limit":1,"extra":false}"""),
            ("sync", """{"collection":"hashIndex","limit":1,"cursor":null}"""),
            ("sync", """{"collection":"hashIndex","limit":101}"""),
            ("sync", """{"collection":"hashIndex","limit":0}"""),
            ("video", """{"id":"test","hashes":{}}"""),
            ("video", """{"id":"video","id":"other"}"""),
            ("video", """{"id":"test"}""" + new string(' ', 64 * 1024)),
            ("video", "{"),
            ("video", """{"id":"\uD800"}"""),
            ("video", """{"\uD800":"bad-key"}"""),
            ("sync", """{"collection":"hashIndex","limit":1,"cursor":"\uDC00"}"""),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SourceApi.PostRawAsync(api, $"v1/{route}", body)).Status);
        }
        using var malformed = new ByteArrayContent([.. "{\"id\":\""u8, 0xff, .. "\"}"u8]);
        using var invalid = await api.PostAsync("v1/video", malformed);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var damaged = await api.PostAsJsonAsync("v1/sync", Request(1, string.Concat(Enumerable.Repeat("🎬", 1024))));
        Assert.Equal(HttpStatusCode.Gone, damaged.StatusCode);
    }

    [Fact]
    [Trait("Case", "MF2-07")]
    public async Task Hashes_and_credentials_never_reach_usage_error_bodies_or_the_log_even_in_invalid_requests()
    {
        using var log = new LogCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = log.Install,
        });
        var admin = await share.CompleteSetupAsync();
        var key = await admin.CreateApiKeyAsync("Library");
        using var api = share.NewApiClient(key.Secret);
        var video = (await admin.PublishDirectlyAsync(CatalogScenario.NewVideo("Departure")))["new-1"];
        var published = HashScenario.Hash(321);
        await admin.AddVersionAsync(video, published);
        var unknown = PacanidoFixture.NewUnknownOsHash();
        var before = (await HashIndexScenario.StateAsync(share)).Sequence;
        await ReadAsync(api);
        await FetchAsync(api, video);

        var failures = new List<string>();
        foreach (var (route, body, expected) in new (string, object, HttpStatusCode)[]
        {
            ("sync", new { collection = "hashIndex", limit = 1, oshash = unknown }, HttpStatusCode.BadRequest),
            ("sync", new { collection = "hashIndex", limit = 1, cursor = unknown }, HttpStatusCode.Gone),
            ("video", new { id = video, hashes = new { oshash = unknown } }, HttpStatusCode.BadRequest),
            ("video", new { id = unknown }, HttpStatusCode.NotFound),
        })
        {
            using var response = await api.PostAsJsonAsync($"v1/{route}", body);
            Assert.Equal(expected, response.StatusCode);
            failures.Add(await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, (await HashIndexScenario.StateAsync(share)).Sequence);
        var tables = await StateInspection.DumpTablesAsync(share.Database);
        new PrivacyCheck().UnknownHashes([unknown]).Surfaces(tables).AssertAbsent();
        new PrivacyCheck().UnknownHashes([unknown])
            .Value("published hash", published).Value("library key", key.Secret)
            .Log("server log", log)
            .Surface("error bodies", string.Join('\n', failures))
            .Surface("cache keys", string.Join('\n', StateInspection.CacheKeys(share.Services)))
            .Surface("key usage", tables["api_usage_daily"])
            .Surface("daily allowance", tables["api_request_allowance"])
            .Surface("dashboard", tables["api_usage_totals_daily"])
            .AssertAbsent();
        Assert.Contains("/v1/sync", log.Text, StringComparison.Ordinal);
        Assert.Contains("/v1/video", log.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "MF2-09")]
    public async Task Pages_and_fetches_count_as_one_request_each_and_a_paused_snapshot_resumes_after_midnight()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var api = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 3);
        await M4ContributionFailureTests.SetLimitAsync(admin, "reader", 2);

        async Task<JsonObject> SendAsync(string path, object body, HttpStatusCode expected, int remaining)
        {
            using var response = await api.PostAsJsonAsync("v1/" + path, body);
            Assert.Equal(expected, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal("2", response.Headers.GetValues("X-RateLimit-Limit").Single());
            Assert.Equal(remaining.ToString(), response.Headers.GetValues("X-RateLimit-Remaining").Single());
            var now = share.Clock.GetUtcNow();
            var reset = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
            Assert.Equal(reset.ToUnixTimeSeconds().ToString(), response.Headers.GetValues("X-RateLimit-Reset").Single());
            if (expected == HttpStatusCode.TooManyRequests)
            {
                Assert.Equal(reset - now, response.Headers.RetryAfter?.Delta);
            }
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }
        var first = await SendAsync("sync", Request(1), HttpStatusCode.OK, 1);
        await SendAsync("video", new { id = Video(1) }, HttpStatusCode.OK, 0);
        var request = Request(2, first.Str("nextCursor"));
        await SendAsync("sync", request, HttpStatusCode.TooManyRequests, 0);
        await SendAsync("video", new { id = Video(1) }, HttpStatusCode.TooManyRequests, 0);
        Assert.Equal(2, await M4ContributionFailureTests.UsedAsync(share));
        share.Clock.Advance(TimeSpan.FromHours(15));
        var last = await SendAsync("sync", request, HttpStatusCode.OK, 1);
        Assert.Equal([Video(2), Video(3)], last["items"]!.AsArray().Select(i => i!.Str("id")));
        Assert.NotNull(last["checkpoint"]);
        await SendAsync("video", new { id = "absent" }, HttpStatusCode.NotFound, 0);
        await reader.SignInAsync(reader.Username);
        await admin.SignInAsync(admin.Username);
        var usage = (await reader.JsonAsync("/api/web/account/api-keys"))["items"]![0]!["recentUsage"]!;
        var dashboard = (await admin.JsonAsync("/api/web/admin/dashboard?range=7"))["api"]!;
        Assert.True(dashboard["hashIndexAvailable"]!.GetValue<bool>());
        Assert.Null(dashboard["hitRate"]);
        foreach (var counts in new[] { usage, dashboard })
        {
            Assert.Equal(4, counts["sourceRequests"]!.GetValue<int>());
            foreach (var field in new[] { "hashChecks", "matches", "misses" })
            {
                Assert.Equal(0, counts[field]!.GetValue<int>());
            }
        }
    }

    [Fact]
    [Trait("Case", "MF2-09")]
    public async Task A_full_page_of_ten_thousand_versions_fits_the_response_budget()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        using var client = share.NewApiClient((await admin.CreateApiKeyAsync("Library")).Secret);
        await SeedAsync(share, 100, versions: 100);
        using var response = await client.PostAsJsonAsync("v1/sync", Request(100));
        var page = await MemberClient.Read<IndexPage>(response);
        Assert.Equal(100, page.Items.Length);
        Assert.All(page.Items, i => Assert.Equal(100, i.Versions.Length));
        Assert.NotNull(page.Checkpoint);
        var size = (await response.Content.ReadAsByteArrayAsync()).Length;
        Assert.InRange(size, 1, 8 * 1024 * 1024);
        output.WriteLine($"100 videos with 100 versions each: {size} bytes including the checkpoint.");
    }
}
