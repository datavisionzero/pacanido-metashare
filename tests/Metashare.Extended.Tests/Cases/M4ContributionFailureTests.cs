using System.Net;
using System.Reflection;
using DotNet.Testcontainers.Containers;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-10 on the Contribution API: missing or unknown keys (401), missing permissions, account restrictions, and a
/// disabled allowance (403), malformed requests (400), conflicts (409), oversized bodies (413), invalid proposals (422),
/// an exhausted allowance (429), and unavailable storage or database (503) answer with safe, actionable error bodies
/// that match the contract. Every authenticated request counts once against the daily allowance whatever its outcome,
/// except the allowance's own refusals and refusals of the account itself.
/// </summary>
public sealed class M4ContributionFailureTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-10")]
    public async Task Refusals_answer_with_actionable_bodies_and_every_authenticated_request_counts_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var secret = (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret;
        using var client = new ContributionClient(share, secret);
        var studio = ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind Pictures" }));

        // 401: no key, an unknown key, a malformed header. None of them counts.
        foreach (var key in new[] { null, "mshr_aaaaaaaaaaaaaaaa_bbbbbbbbbbbbbbbbbbbbbbbb", "not-a-key" })
        {
            using var anonymous = new ContributionClient(share, key!);
            var refused = (await anonymous.GetAsync("capabilities")).Expect(HttpStatusCode.Unauthorized);
            Assert.False(string.IsNullOrWhiteSpace(refused.Json.Str("message")));
        }
        Assert.Equal(0, await UsedAsync(share));

        // Each refusal below counts once, like the successful requests around it.
        var before = await UsedAsync(share);
        (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        // 400: malformed JSON, an unknown member, a missing or invalid operation ID, and a bad cursor.
        (await client.PostAsync("proposals", "{\"items\":[")).Expect(HttpStatusCode.BadRequest, "invalid_request");
        var unknownMember = (await client.PostAsync("proposals", new { items = Array.Empty<object>(), surprise = true })).Expect(HttpStatusCode.BadRequest, "invalid_request");
        Assert.Contains("surprise", unknownMember.Json.Str("message"), StringComparison.Ordinal);
        (await client.PostAsync("proposals", studio, operationKey: null)).Expect(HttpStatusCode.BadRequest, "idempotency_key_required");
        (await client.PostAsync("proposals", studio, operationKey: "short")).Expect(HttpStatusCode.BadRequest, "invalid_idempotency_key");
        (await client.GetAsync("submission-changes?checkpoint=cp1.forged")).Expect(HttpStatusCode.BadRequest, "invalid_cursor");
        // 413: a body over the documented maximum of 1 MiB.
        var huge = "{\"items\":[{\"ref\":\"s\",\"type\":\"studio\",\"action\":\"create\",\"document\":{\"name\":\"" + new string('x', 1_100_000) + "\"}}]}";
        (await client.PostAsync("proposals", huge)).Expect(HttpStatusCode.RequestEntityTooLarge, "request_too_large");
        // 422: every field problem at once, located in the request body.
        var invalid = (await client.PostAsync("proposals", ApiItems.Proposal(
            ApiItems.Create("new-video", "video", new { title = "Harbor Lights", credits = new[] { new { personId = "new-persn", role = "Actor" } } }),
            ApiItems.Create("new-studio", "studio", new { name = "" })))).Expect(HttpStatusCode.UnprocessableEntity, "validation_failed");
        var fields = invalid.Json["fields"]!.AsArray().Select(f => (f!.Str("field"), f.Str("ref"))).ToList();
        Assert.Contains(("items[0].document.credits[0].personId", "new-video"), fields);
        Assert.Contains(("items[1].document.name", "new-studio"), fields);
        // 409: the operation ID reused for different content.
        var operation = ContributionClient.NewOperationKey();
        (await client.PostAsync("drafts", studio, operation)).Expect(HttpStatusCode.Created);
        (await client.PostAsync("drafts", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Other" })), operation))
            .Expect(HttpStatusCode.Conflict, "idempotency_key_reused");
        // A replay counts too.
        (await client.PostAsync("drafts", studio, operation)).Expect(HttpStatusCode.Created);
        // 403: a permission the key lacks.
        (await client.PostAsync($"videos/exvideo000000001/versions/exver00001/confirmations", new { consent = new { fileSize = false, resolution = false, durationSeconds = false } }))
            .Expect(HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Equal(before + 12, await UsedAsync(share));

        // A read-only restriction: reads work, every write is refused with the restriction and how to clear it.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.PublishDocumentAsync("community_rules", "# Rules\n\nBe kind.", "read_only");
        var restricted = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        var restriction = Assert.Single(restricted["restrictions"]!.AsArray())!;
        Assert.Equal(("acknowledgment_required", "read_only", "/help/acknowledgments"), (restriction.Str("code"), restriction.Str("effect"), restriction.Str("webPath")));
        Assert.Equal("acknowledgment_required", restricted["rights"]!["actions"]!.AsArray().Single(a => a!.Str("action") == "submit_proposal")!.Str("blockedBy"));
        (await client.PostAsync("records/batch", new { items = new[] { "exvideo000000001" } }, null)).Expect(HttpStatusCode.OK);
        (await client.PostAsync("proposals/validate", studio, null)).Expect(HttpStatusCode.Forbidden, "acknowledgment_required");
        var blocked = (await client.PostAsync("proposals", studio)).Expect(HttpStatusCode.Forbidden, "acknowledgment_required");
        Assert.Equal("read_only", blocked.Json["details"]!["restriction"]!.Str("effect"));
        Assert.False(string.IsNullOrWhiteSpace(blocked.Json["details"]!["restriction"]!.Str("resolution")));
        (await client.GetAsync("submissions")).Expect(HttpStatusCode.OK);

        // A suspension refuses every request before it counts.
        var counted = await UsedAsync(share);
        await admin.SuspendAsync(carla.Id(), new { until = share.Clock.GetUtcNow().AddDays(2) });
        var suspended = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.Forbidden, "account_suspended");
        Assert.Equal("no_api_access", suspended.Json["details"]!["restriction"]!.Str("effect"));
        Assert.Equal(counted, await UsedAsync(share));
        await admin.LiftSuspensionAsync(carla.Id());

        // 429 once the allowance is used up, with a retry hint; 403 when the role's limit is 0. Neither counts.
        await SetLimitAsync(admin, "contributor", await UsedAsync(share) + 1);
        (await client.GetAsync("submissions")).Expect(HttpStatusCode.OK);
        var exhausted = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.TooManyRequests, "daily_limit_reached");
        Assert.True(exhausted.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal("0", exhausted.Header("X-RateLimit-Remaining"));
        (await client.PostAsync("proposals", studio)).Expect(HttpStatusCode.TooManyRequests, "daily_limit_reached");
        await SetLimitAsync(admin, "contributor", 0);
        (await client.GetAsync("capabilities")).Expect(HttpStatusCode.Forbidden, "api_access_disabled");
        await SetLimitAsync(admin, "contributor", 10_000);
        var reset = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        var midnight = new DateTimeOffset(share.Clock.GetUtcNow().UtcDateTime.Date.AddDays(1), TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal(midnight.ToString(System.Globalization.CultureInfo.InvariantCulture), reset.Header("X-RateLimit-Reset"));
    }

    internal static async Task<int> UsedAsync(TestShare share) =>
        await DatabaseSnapshot.ScalarAsync<int?>(share.Database, "SELECT coalesce(sum(requests), 0)::int FROM api_request_allowance") ?? 0;

    internal static async Task SetLimitAsync(MemberClient admin, string role, int limit)
    {
        using var response = await admin.PatchSettingsAsync(new() { [$"api.daily_limit.{role}"] = limit });
        await MemberClient.Expect(response, HttpStatusCode.OK);
    }
}

/// <summary>M4-10, outages: unavailable image storage and a stopped database answer 503 with a retry hint, never a guess.</summary>
public sealed class M4ContributionOutageTests(IsolatedPostgres postgres, ObjectStorageFixture storage) : IClassFixture<IsolatedPostgres>
{
    [Fact]
    [Trait("Case", "M4-10")]
    public async Task Storage_and_database_outages_answer_503_with_a_retry_hint()
    {
        await using var images = await ImageShare.StartAsync(postgres.Fixture, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        Assert.True((await admin.VerifyStorageAsync()).Verified);
        await admin.SetArtworkAsync(true);
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        var upload = (await client.UploadAsync(TestImages.Jpeg(640, 360))).Expect(HttpStatusCode.Created).Json;

        // Unreachable storage: uploads and image reads are temporarily unavailable; proposals keep working.
        images.Switch.Reachable = false;
        var storageDown = (await client.UploadAsync(TestImages.Jpeg(320, 180))).Expect(HttpStatusCode.ServiceUnavailable, "storage_unavailable");
        Assert.True(storageDown.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        (await client.GetAsync($"images/{upload.Str("id")}")).Expect(HttpStatusCode.ServiceUnavailable, "storage_unavailable");
        (await client.PostAsync("proposals/validate", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind" })), operationKey: null)).Expect(HttpStatusCode.OK);
        images.Switch.Reachable = true;
        (await client.GetAsync($"images/{upload.Str("id")}")).Expect(HttpStatusCode.OK);

        // A stopped database: every operation answers 503 temporarily_unavailable with Retry-After.
        await share.AssertHashIndexBeforeOutageAsync();
        await DatabaseContainer().StopAsync();
        foreach (var call in new[]
        {
            await client.GetAsync("capabilities"),
            await client.GetAsync("submissions"),
            await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind" }))),
        })
        {
            call.Expect(HttpStatusCode.ServiceUnavailable, "temporarily_unavailable");
            Assert.Equal(TimeSpan.FromSeconds(30), call.Headers.RetryAfter?.Delta);
        }
    }

    private IContainer DatabaseContainer()
    {
        var field = typeof(PostgresFixture).GetField("_container", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PostgresFixture no longer keeps its container in the _container field.");
        return (IContainer)field.GetValue(postgres.Fixture)!;
    }
}
