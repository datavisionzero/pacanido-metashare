using System.Net;
using Metashare.Core.ApiKeys;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>M1-08: lookups leave no unknown hash, credential, or private file data, and change only the agreed counters.</summary>
public sealed class M1PrivacyTests(PostgresFixture postgres)
{
    // The file name is unique per run: the exception capture observes the whole process, where other tests submit
    // private paths of their own.
    private readonly string _fileNameMarker = $"holiday-2026-{Guid.NewGuid():N}"[..21];

    private string PrivatePath => $"/home/rhea/Videos/private/{_fileNameMarker}.mp4";

    private const string UsageSql =
        "SELECT coalesce(sum(requests), 0)::bigint, coalesce(sum(hash_checks), 0)::bigint, coalesce(sum(matches), 0)::bigint, coalesce(sum(misses), 0)::bigint FROM api_usage_daily";

    [Fact]
    [Trait("Case", "M1-08")]
    public async Task Successful_unknown_and_malformed_lookups_leave_no_private_trace_and_change_only_usage_counters()
    {
        var logs = new LogCapture();
        using var exceptions = new ExceptionCapture();
        using var metrics = new MetricCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = logs.Install });
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        using var api = share.NewApiClient(world.ReaderKey);
        await MemberClient.Read<CapabilitiesDto>(await api.GetAsync("v1/capabilities"));

        var before = await StateInspection.DumpTablesAsync(share.Database, "api_usage_daily", "api_usage_totals_daily", "api_request_allowance");
        var usageBefore = await UsageAsync(share);
        var allowanceBefore = await AllowanceAsync(share);
        var unknownSingle = PacanidoFixture.NewUnknownOsHash();
        var unknownBatch = PacanidoFixture.NewUnknownOsHash();
        var unknownMalformed = PacanidoFixture.NewUnknownOsHash();
        var unknownSha256 = PacanidoFixture.NewUnknownOsHash() + PacanidoFixture.NewUnknownOsHash() + PacanidoFixture.NewUnknownOsHash() + PacanidoFixture.NewUnknownOsHash();
        var unknowns = new[] { unknownSingle, unknownBatch, unknownMalformed, unknownSha256 };
        // A key secret is base64url and can itself contain '_', so the parts come from the key parser, never from a split.
        Assert.True(ApiKeyToken.TryParse(world.ReaderKey, out var readerKey));
        var wrongKey = $"mshr_{readerKey.KeyId}_{PacanidoFixture.NewUnknownOsHash()}{PacanidoFixture.NewUnknownOsHash()}";
        Assert.True(ApiKeyToken.TryParse(wrongKey, out var wrongToken));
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
            // Wrong JSON types around an unknown hash, and a sha256 of the wrong length.
            ("v1/lookup", $"{{\"hashes\":{{\"oshash\":[\"{unknownMalformed}\"]}}}}"),
            ("v1/lookup", $"{{\"hashes\":{{\"oshash\":{{\"value\":\"{unknownMalformed}\"}}}}}}"),
            ("v1/lookup", $"{{\"hashes\":\"{unknownMalformed}\"}}"),
            ("v1/lookup", $"{{\"hashes\":{{\"sha256\":\"{unknownMalformed}\"}}}}"),
            ("v1/lookup/batch", $"{{\"items\":[{{\"id\":\"{unknownMalformed}\",\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}}]}}"),
            ("v1/lookup/batch", $"{{\"items\":{{\"id\":1,\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}}}}"),
            ("v1/lookup/batch", $"{{\"items\":[{{\"id\":1,\"hashes\":[\"{unknownMalformed}\"]}}]}}"),
        };
        foreach (var (path, body) in malformed)
        {
            var (status, text) = await SourceApi.PostRawAsync(api, path, body);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            responses.Add(text);
        }

        // Batch bodies beyond 64 KiB are refused before parsing, whether or not they declare their length.
        var oversized = $"{{\"items\":[{{\"id\":0,\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}}]{new string(' ', 70 * 1024)}}}";
        foreach (var declareLength in new[] { true, false })
        {
            using var content = new UnsizedContent(oversized, declareLength);
            using var response = await api.PostAsync("v1/lookup/batch", content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"code\":\"request_too_large\"", text, StringComparison.Ordinal);
            responses.Add(text);
        }

        // A file identified only by a sha256 is checked but can never match: 404 alone, missing in a batch. An item with
        // a wrong JSON type is a permanent item error that does not count as a miss.
        var (shaStatus, shaText) = await SourceApi.PostRawAsync(api, "v1/lookup", $"{{\"hashes\":{{\"sha256\":\"{unknownSha256}\"}}}}");
        Assert.Equal(HttpStatusCode.NotFound, shaStatus);
        responses.Add(shaText);
        var (shaBatchStatus, shaBatchText) = await SourceApi.PostRawAsync(api, "v1/lookup/batch",
            $"{{\"items\":[{{\"id\":5,\"hashes\":{{\"sha256\":\"{unknownSha256}\"}}}},{{\"id\":6,\"hashes\":{{\"oshash\":12345,\"sha256\":\"{unknownSha256}\"}}}}]}}");
        Assert.Equal(HttpStatusCode.OK, shaBatchStatus);
        Assert.Equal("{\"results\":[{\"id\":5,\"status\":\"missing\"},{\"id\":6,\"status\":\"error\"}]}", shaBatchText);
        responses.Add(shaBatchText);

        using (var anonymous = share.NewApiClient(wrongKey))
        {
            var (status, text) = await SourceApi.PostRawAsync(anonymous, "v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{unknownMalformed}\"}}}}");
            Assert.Equal(HttpStatusCode.Unauthorized, status);
            responses.Add(text);
        }

        // Only the agreed usage counters changed: one request per authenticated call, one check per submitted item,
        // and matches and misses only for answered items. Malformed and oversized requests count as requests without
        // checks; item errors count as checks without a match or miss.
        var usageAfter = await UsageAsync(share);
        Assert.Equal((3L + malformed.Length + 2 + 2, 4L + 3, 2L, 2L + 2), Delta(usageBefore, usageAfter));
        // The daily allowance counts the same authenticated requests in its one row per member and day (M4-03).
        Assert.Equal(usageAfter.Requests - usageBefore.Requests, await AllowanceAsync(share) - allowanceBefore);
        var after = await StateInspection.DumpTablesAsync(share.Database, "api_usage_daily", "api_usage_totals_daily", "api_request_allowance");
        Assert.Equal(before.Keys, after.Keys);
        foreach (var table in before.Keys)
        {
            Assert.True(before[table] == after[table], $"The table {table} changed during lookups.");
        }

        var tables = await StateInspection.DumpTablesAsync(share.Database);
        Assert.Contains("api_usage_daily", tables.Keys);

        // No unknown hash, credential, or private path survives anywhere. A failure names the kind of value and where it
        // appeared, with the value itself redacted.
        new PrivacyCheck()
            .UnknownHashes(unknowns)
            .Value("full key", world.ReaderKey)
            .Value("key secret", readerKey.Secret)
            .Value("wrong key", wrongKey)
            .Value("wrong key secret", wrongToken.Secret)
            .Value("private path", PrivatePath)
            .Value("file name marker", _fileNameMarker)
            .Log("server log with exception traces", logs)
            .Surface("exceptions raised in the process", exceptions.Text)
            .Surface("metrics", metrics.Text)
            .Surface("caches", string.Join('\n', StateInspection.CacheKeys(share.Services)))
            .Surface("error responses", string.Join('\n', responses))
            .Surfaces(tables.Select(t => KeyValuePair.Create($"table {t.Key}", t.Value)))
            .AssertAbsent();

        // The capture saw the lookups, so the absence above is meaningful.
        Assert.Contains("/v1/lookup", logs.Text, StringComparison.Ordinal);
        Assert.Contains("Microsoft.EntityFrameworkCore.Database.Command", logs.Text, StringComparison.Ordinal);
        Assert.Contains("hash_associations", logs.Text, StringComparison.Ordinal);
        Assert.True(metrics.Count > 0, "No metric measurement was observed.");
    }

    /// <summary>A JSON body that declares its length or, like a chunked upload, does not.</summary>
    private sealed class UnsizedContent : HttpContent
    {
        private readonly byte[] _bytes;
        private readonly bool _declareLength;

        public UnsizedContent(string json, bool declareLength)
        {
            _bytes = System.Text.Encoding.UTF8.GetBytes(json);
            _declareLength = declareLength;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = _bytes.Length;
            return _declareLength;
        }
    }

    private static async Task<long> AllowanceAsync(TestShare share) =>
        long.Parse((await DatabaseSnapshot.TakeAsync(share.Database, "SELECT coalesce(sum(requests), 0)::text FROM api_request_allowance")).Single(),
            System.Globalization.CultureInfo.InvariantCulture);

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
