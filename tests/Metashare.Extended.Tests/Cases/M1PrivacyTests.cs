using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>M1-08: lookups leave no unknown hash, credential, or private file data, and change only the agreed counters.</summary>
public sealed class M1PrivacyTests(PostgresFixture postgres)
{
    private const string PrivatePath = "/home/rhea/Videos/private/holiday-2026.mp4";

    private const string UsageSql =
        "SELECT coalesce(sum(requests), 0)::bigint, coalesce(sum(hash_checks), 0)::bigint, coalesce(sum(matches), 0)::bigint, coalesce(sum(misses), 0)::bigint FROM api_usage_daily";

    [Fact]
    [Trait("Case", "M1-08")]
    public async Task Successful_unknown_and_malformed_lookups_leave_no_private_trace_and_change_only_usage_counters()
    {
        var logs = new LogCapture();
        using var metrics = new MetricCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = logs.Install });
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        using var api = share.NewApiClient(world.ReaderKey);
        await MemberClient.Read<CapabilitiesDto>(await api.GetAsync("v1/capabilities"));

        var before = await StateInspection.DumpTablesAsync(share.Database, "api_usage_daily");
        var usageBefore = await UsageAsync(share);
        var unknownSingle = PacanidoFixture.NewUnknownOsHash();
        var unknownBatch = PacanidoFixture.NewUnknownOsHash();
        var unknownMalformed = PacanidoFixture.NewUnknownOsHash();
        var unknowns = new[] { unknownSingle, unknownBatch, unknownMalformed };
        var keyId = world.ReaderKey.Split('_')[1];
        var wrongKey = $"mshr_{keyId}_{PacanidoFixture.NewUnknownOsHash()}{PacanidoFixture.NewUnknownOsHash()}";
        var responses = new List<string>();

        // A successful single lookup, an unknown single lookup, and a batch with both.
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, unknownSingle)).Status);
        var batch = await SourceApi.LookupBatchAsync(api, (0, PacanidoFixture.KnownOsHash), (1, unknownBatch));
        Assert.Equal(["match", "missing"], batch.Results.OrderBy(r => r.Id).Select(r => r.Status));

        // Malformed lookups, including ones that carry an unknown hash or a private file path.
        var malformed = new (string Path, string Body)[]
        {
            ("v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknownMalformed.ToUpperInvariant()}\"}}}}"),
            ("v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknownMalformed}\""),
            ("v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}},\"path\":\"{PrivatePath}\"}}"),
            ("v1/lookup/batch", $"{{\"items\":[{{\"id\":3,\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}},{{\"id\":3,\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}}]}}"),
            ("v1/lookup/batch", $"{{\"items\":[{{\"id\":1,\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}},\"fileName\":\"{PrivatePath}\"}}]}}"),
        };
        foreach (var (path, body) in malformed)
        {
            var (status, text) = await SourceApi.PostRawAsync(api, path, body);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            responses.Add(text);
        }
        using (var anonymous = share.NewApiClient(wrongKey))
        {
            var (status, text) = await SourceApi.PostRawAsync(anonymous, "v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}}");
            Assert.Equal(HttpStatusCode.Unauthorized, status);
            responses.Add(text);
        }

        // Only the agreed usage counters changed: one request per authenticated call, one check per submitted item,
        // and matches and misses only for answered items. Malformed requests count as requests without checks.
        var usageAfter = await UsageAsync(share);
        Assert.Equal((3L + malformed.Length, 4L, 2L, 2L), Delta(usageBefore, usageAfter));
        var after = await StateInspection.DumpTablesAsync(share.Database, "api_usage_daily");
        Assert.Equal(before.Keys, after.Keys);
        foreach (var table in before.Keys)
        {
            Assert.True(before[table] == after[table], $"The table {table} changed during lookups.");
        }

        // No unknown hash, credential, or private path survives anywhere.
        var secrets = new[] { world.ReaderKey, world.ReaderKey.Split('_')[2], wrongKey, wrongKey.Split('_')[2], PrivatePath, "holiday-2026" };
        var surfaces = new Dictionary<string, string>
        {
            ["server log"] = logs.Text,
            ["metrics"] = metrics.Text,
            ["caches"] = string.Join('\n', StateInspection.CacheKeys(share.Services)),
            ["error responses"] = string.Join('\n', responses),
        };
        foreach (var (table, rows) in await StateInspection.DumpTablesAsync(share.Database))
        {
            surfaces[$"table {table}"] = rows;
        }
        foreach (var (surface, text) in surfaces)
        {
            foreach (var unknown in unknowns)
            {
                Assert.False(text.Contains(unknown, StringComparison.OrdinalIgnoreCase), $"An unknown lookup hash appeared in the {surface}.");
            }
            foreach (var secret in secrets)
            {
                Assert.False(text.Contains(secret, StringComparison.Ordinal), $"A credential or private path appeared in the {surface}.");
            }
        }

        // The capture saw the lookups, so the absence above is meaningful.
        Assert.Contains("/v1/lookup", logs.Text, StringComparison.Ordinal);
        Assert.Contains("Microsoft.EntityFrameworkCore.Database.Command", logs.Text, StringComparison.Ordinal);
        Assert.Contains("hash_associations", logs.Text, StringComparison.Ordinal);
        Assert.True(metrics.Count > 0, "No metric measurement was observed.");
        Assert.Contains("table api_usage_daily", surfaces.Keys);
    }

    private static async Task<(long Requests, long Checks, long Matches, long Misses)> UsageAsync(TestShare share)
    {
        var line = await DatabaseSnapshot.TakeAsync(share.Database,
            $"SELECT concat_ws('|', requests, checks, matches, misses) FROM ({UsageSql}) AS u(requests, checks, matches, misses)");
        var parts = line.Single().Split('|').Select(long.Parse).ToArray();
        return (parts[0], parts[1], parts[2], parts[3]);
    }

    private static (long, long, long, long) Delta((long, long, long, long) a, (long, long, long, long) b) =>
        (b.Item1 - a.Item1, b.Item2 - a.Item2, b.Item3 - a.Item3, b.Item4 - a.Item4);
}
