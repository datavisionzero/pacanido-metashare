using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Cases;

/// <summary>Today's allowance as the API access page reads it.</summary>
public sealed record ApiUsageDto(int Limit, int Used, int Remaining, DateTimeOffset ResetsAt);

/// <summary>
/// M4-03: one daily request counter per member, shared by all keys and both bearer APIs, against the current limit of
/// the member's role. The Contribution API has no operation in this release yet, so a probe endpoint on its route group
/// stands in for one: it runs behind the same key authentication and request checks as every future operation.
/// </summary>
public sealed class M4DailyLimitTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M4-03")]
    public async Task Every_authenticated_request_costs_one_until_the_role_limit_then_429_until_midnight_while_the_web_stays_usable()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage, ContributionProbe.Install);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var cover = (await admin.UploadAsync(Testing.TestImages.Jpeg(320, 180))).Id;
        var videoId = (await admin.PublishDirectlyAsync(ImageScenario.VideoWithImages("Signal study", "new-1", [cover])))["new-1"];
        await admin.AddVersionAsync(videoId, HashScenario.Hash(1));
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        var library = (await reader.CreateApiKeyAsync("Library")).Secret;
        var editor = (await reader.CreateApiKeyAsync("Editor")).Secret;
        using var first = share.NewApiClient(library);
        using var second = share.NewApiClient(editor);

        // Every role starts with 10,000 requests per member and day.
        var settings = await admin.GetAsync<JsonObject>("/api/web/admin/settings");
        foreach (var role in new[] { "reader", "contributor", "trusted_contributor", "moderator", "administrator" })
        {
            Assert.Contains($"\"api.daily_limit.{role}\"", settings.ToJsonString(), StringComparison.Ordinal);
        }
        var midnight = new DateTimeOffset(share.Clock.GetUtcNow().UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        Assert.Equal(new ApiUsageDto(10_000, 0, 10_000, midnight), await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage"));

        // Each response carries the limit, the remaining requests, and the reset (Unix seconds of the next midnight UTC).
        using (var discovery = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);
            AssertAllowance(discovery, 10_000, 9_999, midnight);
        }

        // Lowering the role's limit applies to the next request, against the count as it stands.
        await SetLimitAsync(admin, "reader", 8);
        using (var next = await second.GetAsync("v1/capabilities"))
        {
            AssertAllowance(next, 8, 6, midnight);
        }

        // A miss, its retry, a full batch of 100, an image, a catalog page, and a Contribution API request each cost one.
        var unknown = PacanidoFixture.NewUnknownOsHash();
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(first, unknown)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(first, unknown)).Status);
        var batch = await SourceApi.LookupBatchAsync(second, [.. Enumerable.Range(0, 100).Select(i => (i, i == 0 ? HashScenario.Hash(1) : HashScenario.Hash(1000 + i)))]);
        Assert.Equal(100, batch.Results.Count);
        using (var image = await first.GetAsync($"v1/artwork/{cover}"))
        {
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            AssertAllowance(image, 8, 2, midnight);
        }
        Assert.Single((await SourceApi.CatalogAsync(second, new { collection = "videos", limit = 1 })).Items);
        using (var probe = await second.GetAsync("contributions/v1/" + ContributionProbe.Path))
        {
            Assert.Equal(HttpStatusCode.NoContent, probe.StatusCode);
            AssertAllowance(probe, 8, 0, midnight);
        }

        // Requests without a valid key never count.
        using (var anonymous = share.NewApiClient(null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("v1/capabilities")).StatusCode);
        }
        using (var invalid = share.NewApiClient(library[..^4] + "AAAA"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync("v1/capabilities")).StatusCode);
        }

        // Exhausted: both keys, both APIs, and a new key get 429 with the time until midnight UTC.
        var replacement = (await reader.CreateApiKeyAsync("Replacement")).Secret;
        using var third = share.NewApiClient(replacement);
        var untilMidnight = (int)Math.Ceiling((midnight - share.Clock.GetUtcNow()).TotalSeconds);
        foreach (var request in new Func<Task<HttpResponseMessage>>[]
        {
            () => first.GetAsync("v1/capabilities"),
            () => second.PostAsJsonAsync("v1/lookup", new { hashes = new { oshash = unknown } }),
            () => third.GetAsync($"v1/artwork/{cover}"),
            () => first.GetAsync("contributions/v1/" + ContributionProbe.Path),
        })
        {
            using var response = await request();
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(untilMidnight), response.Headers.RetryAfter!.Delta);
            AssertAllowance(response, 8, 0, midnight);
            Assert.Contains("\"code\":\"daily_limit_reached\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // The web app stays usable and shows the state without spending a request.
        Assert.Equal(new ApiUsageDto(8, 8, 0, midnight), await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage"));
        Assert.NotNull(await reader.RecordAsync(videoId));

        // A role change keeps the day's usage and applies the new role's limit at once.
        var readerId = await admin.MemberIdAsync("rhea");
        using (var promotion = await admin.SendAsync(HttpMethod.Put, $"/api/web/admin/members/{readerId}/role", new { role = "contributor" }))
        {
            Assert.True(promotion.IsSuccessStatusCode, $"The role change returned {(int)promotion.StatusCode}.");
        }
        await SetLimitAsync(admin, "contributor", 10);
        using (var promoted = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
            AssertAllowance(promoted, 10, 1, midnight);
        }

        // Zero disables API access for the role with 403; the web stays available.
        await SetLimitAsync(admin, "contributor", 0);
        using (var disabled = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, disabled.StatusCode);
            Assert.Contains("\"code\":\"api_access_disabled\"", await disabled.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(0, (await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage")).Limit);

        // Refused requests did not count: the tenth request still succeeds, the eleventh does not.
        await SetLimitAsync(admin, "contributor", 10);
        using (var last = await first.GetAsync("v1/capabilities"))
        {
            AssertAllowance(last, 10, 0, midnight);
        }
        using (var exhausted = await first.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, exhausted.StatusCode);
        }

        // Midnight UTC starts a new count.
        share.Clock.Advance(midnight - share.Clock.GetUtcNow());
        using (var nextDay = await second.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.OK, nextDay.StatusCode);
            AssertAllowance(nextDay, 10, 9, midnight.AddDays(1));
        }
        Assert.Equal(new ApiUsageDto(10, 1, 9, midnight.AddDays(1)), await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage"));
    }

    [Fact]
    [Trait("Case", "M4-03")]
    public async Task Parallel_requests_through_two_keys_never_exceed_the_limit()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        await SetLimitAsync(admin, "reader", 25);
        using var first = share.NewApiClient((await reader.CreateApiKeyAsync("Library")).Secret);
        using var second = share.NewApiClient((await reader.CreateApiKeyAsync("Editor")).Secret);

        var responses = await Task.WhenAll(Enumerable.Range(0, 80).Select(async i =>
        {
            using var response = await (i % 2 == 0 ? first : second).GetAsync("v1/capabilities");
            return response.StatusCode;
        }));
        Assert.Equal(25, responses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(55, responses.Count(s => s == HttpStatusCode.TooManyRequests));
        Assert.Equal(25, (await reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage")).Used);
    }

    private static async Task SetLimitAsync(MemberClient admin, string role, int limit)
    {
        using var response = await admin.PatchSettingsAsync(new() { [$"api.daily_limit.{role}"] = limit });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }

    private static void AssertAllowance(HttpResponseMessage response, int limit, int remaining, DateTimeOffset resetsAt)
    {
        Assert.Equal(limit.ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-RateLimit-Limit")));
        Assert.Equal(remaining.ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-RateLimit-Remaining")));
        Assert.Equal(resetsAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), Assert.Single(response.Headers.GetValues("X-RateLimit-Reset")));
    }
}

/// <summary>
/// A test-only operation on the Contribution API route group, which runs behind the same key authentication and
/// request checks as every Contribution API operation. It is added to the module list of one test share only.
/// </summary>
public sealed class ContributionProbe : IFeatureModule
{
    public const string Path = "test-probe";

    public static void Install(IServiceCollection services)
    {
        var existing = (FeatureModuleList)services.Single(d => d.ServiceType == typeof(FeatureModuleList)).ImplementationInstance!;
        services.Replace(ServiceDescriptor.Singleton(new FeatureModuleList([.. existing.Modules, new ContributionProbe()])));
    }

    public void ConfigureServices(IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
    }

    public void MapEndpoints(MetashareRoutes routes) =>
        routes.ContributionApi.MapGet("/" + Path, () => Microsoft.AspNetCore.Http.Results.NoContent());
}
