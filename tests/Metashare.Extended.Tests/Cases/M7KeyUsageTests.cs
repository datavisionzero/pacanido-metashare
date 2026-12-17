using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M7-07: the API access page shows each of the owner's keys with its hash checks, matches, misses, and hit rate of
/// the last 30 days. Another member never sees them, per-key rows older than 400 days are removed, and no row holds a
/// hash (decision records 0027 #2 and 0034 #2).
/// </summary>
public sealed class M7KeyUsageTests(PostgresFixture postgres)
{
    private const string Keys = "/api/web/account/api-keys";

    [Fact]
    [Trait("Case", "M7-07")]
    public async Task Each_key_shows_its_last_30_days_to_its_owner_and_rows_go_after_400_days()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var created = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Harbor at dawn" }),
            M2Scenario.Create("b", "video", new { title = "Harbor at dusk" }, explanation: "Another recording."));
        var known = new[] { HashScenario.Hash(7001), HashScenario.Hash(7002) };
        await world.Admin.AddVersionAsync(created["a"], known[0]);
        await world.Admin.AddVersionAsync(created["b"], known[1]);
        var unknown = PacanidoFixture.NewUnknownOsHash();

        var living = await world.Reader.CreateApiKeyAsync("Living room");
        await world.Reader.CreateApiKeyAsync("Office");
        using (var api = share.NewApiClient(living.Secret))
        {
            var items = known.Append(unknown).Select((hash, i) => new { id = i, hashes = new { oshash = hash } });
            using var response = await api.PostAsJsonAsync("v1/lookup/batch", new { items }, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // The owner reads each key's counts: 3 checks, 2 matches, 1 miss on one key, nothing on the other.
        var usage = await UsageAsync(world.Reader);
        Assert.Equal((30, 3L, 2L, 1L), usage["Living room"]);
        Assert.Equal((30, 0L, 0L, 0L), usage["Office"]);
        // Another member's list holds only their own keys, so the counts of Rhea's keys never reach Carla.
        await world.Carla.CreateApiKeyAsync("Editor");
        var carla = await UsageAsync(world.Carla);
        Assert.Equal(["Editor"], carla.Keys);
        Assert.Equal((30, 0L, 0L, 0L), carla["Editor"]);

        // The rows hold counts per key and day, never a hash.
        var columns = await DatabaseSnapshot.ScalarAsync<string>(share.Database, """
            SELECT string_agg(column_name, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_name = 'api_usage_daily'
            """);
        Assert.Equal("api_key_id,day,hash_checks,matches,member_id,misses,requests", columns);
        var text = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT coalesce(string_agg(t::text, ' '), '') FROM api_usage_daily t");
        Assert.DoesNotContain(unknown, text!, StringComparison.OrdinalIgnoreCase);
        Assert.All(known, hash => Assert.DoesNotContain(hash, text!, StringComparison.OrdinalIgnoreCase));

        // 31 days later the lookups fall out of the 30 days the page sums, while the row is still kept.
        share.Clock.Advance(TimeSpan.FromDays(31));
        await share.RunDueActionsAsync();
        await world.Reader.SignInAsync(world.Reader.Username);
        Assert.Equal((30, 0L, 0L, 0L), (await UsageAsync(world.Reader))["Living room"]);
        Assert.Equal(1L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM api_usage_daily"));

        // After 400 days the daily statistics run removes the row.
        share.Clock.Advance(TimeSpan.FromDays(370));
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ArchiveScenario.CountAsync(share, "SELECT count(*) FROM api_usage_daily"));
    }

    private static async Task<Dictionary<string, (int Days, long Checks, long Matches, long Misses)>> UsageAsync(MemberClient member)
    {
        var list = await member.GetAsync<JsonObject>(Keys);
        return list["items"]!.AsArray().ToDictionary(
            k => k!["name"]!.GetValue<string>(),
            k =>
            {
                var usage = k!["recentUsage"]!;
                return (usage["days"]!.GetValue<int>(), usage["hashChecks"]!.GetValue<long>(), usage["matches"]!.GetValue<long>(), usage["misses"]!.GetValue<long>());
            });
    }
}
