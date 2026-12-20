using System.Net;
using System.Reflection;
using System.Text;
using DotNet.Testcontainers.Containers;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-10 on the Metadata Source API: missing credentials, insufficient rights, bad input, an exhausted allowance, an
/// unreachable image storage, and a stopped database container answer 401, 403, 400, 429, and 503 with a retry hint
/// on every source path, never a miss. M1-08 extended to these paths: the unknown hashes sent on the failure and
/// throttling paths appear in no log, exception, table, cache, or error response.
/// </summary>
public sealed class M4SourceFailureTests(IsolatedPostgres postgres, ObjectStorageFixture storage) : IClassFixture<IsolatedPostgres>
{
    [Fact]
    [Trait("Case", "M4-10")]
    [Trait("Case", "M1-08")]
    [Trait("Case", "MF2-03")]
    public async Task Every_source_path_answers_401_403_400_429_and_503_without_a_miss_or_a_trace_of_unknown_hashes()
    {
        var logs = new LogCapture();
        using var exceptions = new ExceptionCapture();
        await using var images = await ImageShare.StartAsync(postgres.Fixture, storage, logs.Install);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var contributor = await share.AddMemberAsync(admin, "contributor", "carla");
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        var cover = (await admin.UploadAsync(TestImages.Jpeg(640, 360))).Id;
        var video = (await admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("Signal study", "v", [cover])))["v"];
        var known = HashScenario.Hash(90);
        await admin.AddVersionAsync(video, known);
        var readKey = (await reader.CreateApiKeyAsync("Library")).Secret;
        var confirmKey = (await contributor.CreateApiKeyAsync("Confirmations", "confirm")).Secret;
        using var api = share.NewApiClient(readKey);
        var unknowns = new List<string>();
        var responses = new List<string>();

        // 401 without a valid key and 403 without Read, on every path.
        foreach (var (key, expected) in new[] { ((string?)null, HttpStatusCode.Unauthorized), ("mshr_not_a_key", HttpStatusCode.Unauthorized), (confirmKey, HttpStatusCode.Forbidden) })
        {
            using var client = share.NewApiClient(key);
            foreach (var (path, response) in await SendAllAsync(client, cover, known, Unknown(unknowns)))
            {
                Assert.True(expected == response.Status, $"{path} answered {(int)response.Status} instead of {(int)expected}.");
                responses.Add(response.Body);
            }
        }

        // 400 for malformed input on every operation with a body.
        foreach (var (path, body) in new[]
        {
            ("v1/lookup", "{\"hashes\":{\"oshash\":\"" + Unknown(unknowns) + "\""),
            ("v1/lookup", "{\"hashes\":{\"oshash\":\"" + Unknown(unknowns) + "\",\"md5\":\"" + Unknown(unknowns) + "\"}}"),
            ("v1/lookup/batch", "{\"items\":{\"id\":0,\"hashes\":{\"oshash\":\"" + Unknown(unknowns) + "\"}}}"),
            ("v1/catalog", "{\"collection\":\"films\",\"limit\":1}"),
            ("v1/search", "{\"collection\":\"videos\",\"limit\":1}"),
            ("v1/sync", """{"collection":"hashIndex","limit":0}"""),
            ("v1/video", """{"id":"test","extra":false}"""),
        })
        {
            var (status, text) = await SourceApi.PostRawAsync(api, path, body);
            Assert.True(status == HttpStatusCode.BadRequest, $"{path} answered {(int)status} to malformed input.");
            responses.Add(text);
        }

        // Unreachable image storage: artwork is temporarily unavailable, documents and lookups keep working.
        images.Switch.Reachable = false;
        using (var artwork = await api.GetAsync($"v1/artwork/{cover}"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, artwork.StatusCode);
            Assert.NotNull(artwork.Headers.RetryAfter?.Delta);
            Assert.Contains("\"code\":\"storage_unavailable\"", await artwork.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, known)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, Unknown(unknowns))).Status);
        Assert.Equal(video, Assert.Single((await IndexApi.PageAsync(api)).Items).Id);
        Assert.Equal(video, (await IndexApi.FetchAsync(api, video))["video"]!.Str("id"));
        images.Switch.Reachable = true;

        // 429 once the daily allowance is used up, on every path including discovery and artwork.
        var used = (await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage")).Used;
        await SetReaderLimitAsync(admin, used + 1);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, Unknown(unknowns))).Status);
        foreach (var (path, response) in await SendAllAsync(api, cover, known, Unknown(unknowns)))
        {
            Assert.True(response.Status == HttpStatusCode.TooManyRequests, $"{path} answered {(int)response.Status} after the allowance was used up.");
            Assert.True(response.RetryAfter > 0, $"{path} gave no retry hint.");
            Assert.Contains("\"code\":\"daily_limit_reached\"", response.Body, StringComparison.Ordinal);
            responses.Add(response.Body);
        }
        await SetReaderLimitAsync(admin, 10_000);
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, known)).Status);

        var tables = await StateInspection.DumpTablesAsync(share.Database);

        // A stopped database container: 503 with a retry hint on every path, and the web API too. Never a miss.
        await share.AssertHashIndexBeforeOutageAsync();
        await DatabaseContainer().StopAsync();
        foreach (var (path, response) in await SendAllAsync(api, cover, known, Unknown(unknowns)))
        {
            Assert.True(response.Status == HttpStatusCode.ServiceUnavailable, $"{path} answered {(int)response.Status} while the database was stopped.");
            Assert.Equal(30, response.RetryAfter);
            Assert.Contains("\"code\":\"temporarily_unavailable\"", response.Body, StringComparison.Ordinal);
            responses.Add(response.Body);
        }
        using (var web = await reader.SendAsync(HttpMethod.Get, "/api/web/account/api-usage", null))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, web.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(30), web.Headers.RetryAfter?.Delta);
        }
        Assert.Contains("Service unavailable while processing a request", logs.Text, StringComparison.Ordinal);

        var surfaces = new Dictionary<string, string>
        {
            ["server log with exception traces"] = logs.Text,
            ["exceptions raised in the process"] = exceptions.Text,
            ["caches"] = string.Join('\n', StateInspection.CacheKeys(share.Services)),
            ["error responses"] = string.Join('\n', responses),
        };
        foreach (var (table, rows) in tables)
        {
            surfaces[$"table {table}"] = rows;
        }
        foreach (var (surface, text) in surfaces)
        {
            foreach (var unknown in unknowns)
            {
                Assert.False(text.Contains(unknown, StringComparison.OrdinalIgnoreCase), $"An unknown lookup hash appeared in the {surface}.");
            }
            Assert.False(text.Contains(readKey, StringComparison.Ordinal), $"The API key appeared in the {surface}.");
        }
        Assert.Equal(11, unknowns.Count);
        Assert.Contains("   at ", logs.Text, StringComparison.Ordinal);
    }

    private static string Unknown(List<string> unknowns)
    {
        var hash = PacanidoFixture.NewUnknownOsHash();
        unknowns.Add(hash);
        return hash;
    }

    /// <summary>Send one request to each Metadata Source operation.</summary>
    private static async Task<List<(string Path, Answer Response)>> SendAllAsync(HttpClient client, string image, string known, string unknown)
    {
        var requests = new (string Path, Func<Task<HttpResponseMessage>> Send)[]
        {
            ("v1/capabilities", () => client.GetAsync("v1/capabilities")),
            ("v1/artwork", () => client.GetAsync($"v1/artwork/{image}")),
            ("v1/lookup", () => Post(client, "v1/lookup", "{\"hashes\":{\"oshash\":\"" + unknown + "\"}}")),
            ("v1/lookup/batch", () => Post(client, "v1/lookup/batch",
                "{\"items\":[{\"id\":0,\"hashes\":{\"oshash\":\"" + known + "\"}},{\"id\":1,\"hashes\":{\"oshash\":\"" + unknown + "\"}}]}")),
            ("v1/catalog", () => Post(client, "v1/catalog", "{\"collection\":\"videos\",\"limit\":1}")),
            ("v1/search", () => Post(client, "v1/search", "{\"collection\":\"videos\",\"limit\":1,\"query\":\"Signal\"}")),
            ("v1/sync", () => Post(client, "v1/sync", """{"collection":"hashIndex","limit":1}""")),
            ("v1/video", () => Post(client, "v1/video", """{"id":"test"}""")),
        };
        var answers = new List<(string, Answer)>();
        foreach (var (path, send) in requests)
        {
            using var response = await send();
            Assert.Null(response.Headers.Location);
            answers.Add((path, new Answer(response.StatusCode, (int?)response.Headers.RetryAfter?.Delta?.TotalSeconds, await response.Content.ReadAsStringAsync())));
        }
        return answers;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, string json) =>
        client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

    private static async Task SetReaderLimitAsync(MemberClient admin, int limit)
    {
        using var response = await admin.PatchSettingsAsync(new() { ["api.daily_limit.reader"] = limit });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    private IContainer DatabaseContainer()
    {
        var field = typeof(PostgresFixture).GetField("_container", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PostgresFixture no longer keeps its container in the _container field.");
        return (IContainer)field.GetValue(postgres.Fixture)!;
    }

    private sealed record Answer(HttpStatusCode Status, int? RetryAfter, string Body);
}
