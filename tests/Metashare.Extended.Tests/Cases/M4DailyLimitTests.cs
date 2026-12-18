using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>Today's allowance as the API access page reads it.</summary>
public sealed record ApiUsageDto(int Limit, int Used, int Remaining, DateTimeOffset ResetsAt);

/// <summary>
/// M4-03: one daily request counter per member, shared by all keys and both bearer APIs, against the current limit of
/// the member's role. Every authenticated request costs one, on the Metadata Source API and on real Contribution API
/// operations alike, including misses, retries, an idempotent replay of a write, images, and a full batch. The web app
/// stays usable when the allowance is used up or switched off.
/// </summary>
public sealed class M4DailyLimitTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M4-03")]
    public async Task Every_authenticated_request_costs_one_until_the_role_limit_then_429_until_midnight_while_the_web_stays_usable()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var cover = (await admin.UploadAsync(Testing.TestImages.Jpeg(320, 180))).Id;
        var videoId = (await admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("Signal study", "new-1", [cover])))["new-1"];
        await admin.AddVersionAsync(videoId, HashScenario.Hash(1));
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var library = (await carla.CreateApiKeyAsync("Library")).Secret;
        var editor = (await carla.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions")).Secret;
        using var first = share.NewApiClient(library);
        using var second = share.NewApiClient(editor);
        using var firstContributions = new ContributionClient(share, library);
        using var secondContributions = new ContributionClient(share, editor);

        // Every role starts with 10,000 requests per member and day.
        var settings = await admin.GetAsync<JsonObject>("/api/web/admin/settings");
        foreach (var role in new[] { "reader", "contributor", "trusted_contributor", "moderator", "administrator" })
        {
            Assert.Contains($"\"api.daily_limit.{role}\"", settings.ToJsonString(), StringComparison.Ordinal);
        }
        var midnight = new DateTimeOffset(share.Clock.GetUtcNow().UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        Assert.Equal(new ApiUsageDto(10_000, 0, 10_000, midnight), await carla.GetAsync<ApiUsageDto>("/api/web/account/api-usage"));

        // Each response carries the limit, the remaining requests, and the reset (Unix seconds of the next midnight UTC).
        using (var discovery = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
            AssertAllowance(discovery.Headers, 10_000, 9_999, midnight);
        }

        // Lowering the role's limit applies to the next request, against the count as it stands, on either API.
        await SetLimitAsync(admin, "contributor", 10);
        var contributionDiscovery = (await secondContributions.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        AssertAllowance(contributionDiscovery.Headers, 10, 8, midnight);
        Assert.Equal(10, contributionDiscovery.Json["dailyRequests"]!["limit"]!.GetValue<int>());

        // A miss, its retry, a full batch of 100, an image, a catalog page, a Contribution API write, the replay of that
        // write with the same operation ID, and a Contribution API read each cost one, whichever key sends them.
        var unknown = PacanidoFixture.NewUnknownOsHash();
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(first, unknown)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(first, unknown)).Status);
        var batch = await SourceApi.LookupBatchAsync(second, [.. Enumerable.Range(0, 100).Select(i => (i, i == 0 ? HashScenario.Hash(1) : HashScenario.Hash(1000 + i)))]);
        Assert.Equal(100, batch.Results.Count);
        using (var image = await first.GetAsync($"v1/artwork/{cover}"))
        {
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            AssertAllowance(image.Headers, 10, 4, midnight);
        }
        Assert.Single((await SourceApi.CatalogAsync(second, new { collection = "videos", limit = 1 })).Items);
        var operation = ContributionClient.NewOperationKey();
        var draft = ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind Pictures" }));
        var created = (await secondContributions.PostAsync("drafts", draft, operation)).Expect(HttpStatusCode.Created);
        AssertAllowance(created.Headers, 10, 2, midnight);
        var replayed = (await secondContributions.PostAsync("drafts", draft, operation)).Expect(HttpStatusCode.Created);
        Assert.Equal("true", replayed.Header("Idempotency-Replayed"));
        AssertAllowance(replayed.Headers, 10, 1, midnight);
        var read = (await firstContributions.GetAsync("records?type=video&q=Signal")).Expect(HttpStatusCode.OK);
        AssertAllowance(read.Headers, 10, 0, midnight);
        Assert.Equal(10, (await carla.GetAsync<ApiUsageDto>("/api/web/account/api-usage")).Used);

        // Requests without a valid key never count.
        using (var anonymous = share.NewApiClient(null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("v1/capabilities")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("contributions/v1/capabilities")).StatusCode);
        }
        using (var invalid = share.NewApiClient(library[..^4] + "AAAA"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync("v1/capabilities")).StatusCode);
        }

        // Exhausted: both keys, both APIs, reads and writes, and a new key get 429 with the time until midnight UTC.
        var replacement = (await carla.CreateApiKeyAsync("Replacement", "read", "contribute")).Secret;
        using var third = share.NewApiClient(replacement);
        using var thirdContributions = new ContributionClient(share, replacement);
        var untilMidnight = TimeSpan.FromSeconds((int)Math.Ceiling((midnight - share.Clock.GetUtcNow()).TotalSeconds));
        foreach (var request in new Func<Task<HttpResponseMessage>>[]
        {
            () => first.GetAsync("v1/capabilities"),
            () => second.PostAsJsonAsync("v1/lookup", new { hashes = new { oshash = unknown } }),
            () => third.GetAsync($"v1/artwork/{cover}"),
        })
        {
            using var response = await request();
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(untilMidnight, response.Headers.RetryAfter!.Delta);
            AssertAllowance(response.Headers, 10, 0, midnight);
            Assert.Contains("\"code\":\"daily_limit_reached\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        foreach (var call in new[]
        {
            await firstContributions.GetAsync("capabilities"),
            await secondContributions.PostAsync("drafts", ApiItems.Proposal(ApiItems.Create("t", "tag", new { name = "Harbor" }))),
            await thirdContributions.PostAsync("proposals/validate", draft, operationKey: null),
        })
        {
            call.Expect(HttpStatusCode.TooManyRequests, "daily_limit_reached");
            Assert.Equal(untilMidnight, call.Headers.RetryAfter!.Delta);
            AssertAllowance(call.Headers, 10, 0, midnight);
        }

        // The web app stays usable, for reading and for contributing, and shows the state without spending a request.
        Assert.Equal(new ApiUsageDto(10, 10, 0, midnight), await carla.GetAsync<ApiUsageDto>("/api/web/account/api-usage"));
        Assert.NotNull(await carla.RecordAsync(videoId));
        Assert.NotEqual(Guid.Empty, (await carla.CreateDraftAsync(CatalogScenario.NewVideo("Harbor lights"))).Id);

        // A role change keeps the day's usage and applies the new role's limit at once.
        await admin.ChangeRoleAsync(carla.Id(), "trusted_contributor");
        await SetLimitAsync(admin, "trusted_contributor", 12);
        using (var promoted = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
            AssertAllowance(promoted.Headers, 12, 1, midnight);
        }

        // Zero disables API access for the role with 403 on both APIs; the web stays available.
        await SetLimitAsync(admin, "trusted_contributor", 0);
        using (var disabled = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, disabled.StatusCode);
            Assert.Contains("\"code\":\"api_access_disabled\"", await disabled.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        (await secondContributions.GetAsync("submissions")).Expect(HttpStatusCode.Forbidden, "api_access_disabled");
        Assert.Equal(0, (await carla.GetAsync<ApiUsageDto>("/api/web/account/api-usage")).Limit);
        Assert.NotNull(await carla.RecordAsync(videoId));

        // Refused requests did not count: the twelfth request still succeeds, the thirteenth does not.
        await SetLimitAsync(admin, "trusted_contributor", 12);
        var last = (await secondContributions.GetAsync("drafts")).Expect(HttpStatusCode.OK);
        AssertAllowance(last.Headers, 12, 0, midnight);
        using (var exhausted = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, exhausted.StatusCode);
        }

        // Midnight UTC starts a new count for every key and both APIs.
        share.Clock.Advance(midnight - share.Clock.GetUtcNow());
        using (var nextDay = await second.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.OK, nextDay.StatusCode);
            AssertAllowance(nextDay.Headers, 12, 11, midnight.AddDays(1));
        }
        AssertAllowance((await firstContributions.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Headers, 12, 10, midnight.AddDays(1));
        Assert.Equal(new ApiUsageDto(12, 2, 10, midnight.AddDays(1)), await carla.GetAsync<ApiUsageDto>("/api/web/account/api-usage"));
    }

    [Fact]
    [Trait("Case", "M4-03")]
    public async Task Parallel_requests_through_two_keys_on_both_apis_never_exceed_the_limit()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        await SetLimitAsync(admin, "reader", 25);
        using var first = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);
        using var second = share.NewApiClient((await reader.CreateApiKeyAsync("Editor")).Secret);

        // Half the requests ask source discovery through one key, half contribution discovery through the other.
        var responses = await Task.WhenAll(Enumerable.Range(0, 80).Select(async i =>
        {
            using var response = await (i % 2 == 0 ? first.GetAsync("v1/capabilities") : second.GetAsync("contributions/v1/capabilities"));
            return response.StatusCode;
        }));
        // Exactly the limit succeeds and every other request is refused by the limit. Any other status, such as a 503 when
        // the share ran out of database connections, is a defect, never deliberate throttling, so the whole distribution
        // is compared (decision record 0031: the bounded pool makes excess requests wait instead of failing).
        var distribution = string.Join(", ", responses.GroupBy(s => (int)s).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"));
        Assert.Equal("200x25, 429x55", distribution);
        Assert.Equal(25, (await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage")).Used);
        Assert.Equal(25, await M4ContributionFailureTests.UsedAsync(share));
    }

    private static async Task SetLimitAsync(MemberClient admin, string role, int limit)
    {
        using var response = await admin.PatchSettingsAsync(new() { [$"api.daily_limit.{role}"] = limit });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    private static void AssertAllowance(HttpResponseHeaders headers, int limit, int remaining, DateTimeOffset resetsAt)
    {
        Assert.Equal(limit.ToString(CultureInfo.InvariantCulture), Assert.Single(headers.GetValues("X-RateLimit-Limit")));
        Assert.Equal(remaining.ToString(CultureInfo.InvariantCulture), Assert.Single(headers.GetValues("X-RateLimit-Remaining")));
        Assert.Equal(resetsAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), Assert.Single(headers.GetValues("X-RateLimit-Reset")));
    }
}
