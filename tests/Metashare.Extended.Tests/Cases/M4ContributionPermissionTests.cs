using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M4-02: the Read, Confirm, Contribute, and Manage submissions permissions of a key, alone and in combination, within
/// the member's current role. Revisions need Contribute and Manage submissions. Expiry, revocation, and demotion apply
/// to the next request. No key reaches review, moderation, or administration.
/// </summary>
public sealed class M4ContributionPermissionTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M4-02")]
    public async Task Each_permission_alone_and_in_combination_allows_exactly_its_operations()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor at dawn" })))["v"];
        var version = await admin.AddVersionAsync(video, HashScenario.Hash(201));

        async Task<ContributionClient> KeyAsync(params string[] permissions) =>
            new(share, (await carla.CreateApiKeyAsync(string.Join("+", permissions), permissions)).Secret);
        using var read = await KeyAsync("read");
        using var confirm = await KeyAsync("confirm");
        using var contribute = await KeyAsync("contribute");
        using var manage = await KeyAsync("manage_submissions");
        using var both = await KeyAsync("contribute", "manage_submissions");

        var newStudio = ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind Pictures" }));

        // Read: discovery, the published profile and published records.
        (await read.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        (await read.GetAsync("records?type=video&q=Harbor")).Expect(HttpStatusCode.OK);
        (await read.GetAsync($"records/{video}")).Expect(HttpStatusCode.OK);
        AssertMissing(await read.PostAsync("proposals", newStudio), "contribute");
        AssertMissing(await read.GetAsync("drafts"), "manage_submissions");
        AssertMissing(await read.PostAsync($"videos/{video}/versions/{version}/confirmations", NoDetails), "confirm");

        // Confirm: records are readable for matching, and matches can be confirmed and reported.
        (await confirm.GetAsync($"records/{video}")).Expect(HttpStatusCode.OK);
        (await confirm.PostAsync($"videos/{video}/versions/{version}/confirmations", NoDetails)).Expect(HttpStatusCode.Created);
        (await confirm.GetAsync("match-reports")).Expect(HttpStatusCode.OK);
        AssertMissing(await confirm.PostAsync("proposals/validate", newStudio, operationKey: null), "contribute");
        AssertMissing(await confirm.GetAsync("submissions"), "manage_submissions");

        // Contribute: preview, submit, add versions, upload; following the submission needs Manage submissions.
        (await contribute.PostAsync("proposals/validate", newStudio, operationKey: null)).Expect(HttpStatusCode.OK);
        var submitted = (await contribute.PostAsync("proposals", newStudio)).Expect(HttpStatusCode.Created);
        var id = submitted.SubmissionId();
        AssertMissing(await contribute.GetAsync($"submissions/{id}"), "manage_submissions");
        AssertMissing(await contribute.PostAsync($"submissions/{id}/withdraw", new { revision = 1 }), "manage_submissions");
        AssertMissing(await contribute.GetAsync("match-reports"), "confirm");

        // Manage submissions: drafts, the own submissions, comments, and withdrawal; revising needs Contribute too.
        (await manage.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.OK);
        (await manage.GetAsync("submissions")).Expect(HttpStatusCode.OK);
        (await manage.GetAsync($"submissions/{id}/comments")).Expect(HttpStatusCode.OK);
        var draft = (await manage.PostAsync("drafts", newStudio)).Expect(HttpStatusCode.Created).Json;
        var revision = new { revision = 1, items = new[] { ApiItems.Patch("s", new { name = "Northwind Films" }) } };
        AssertMissing(await manage.PostAsync($"submissions/{id}/validate", revision, null), "contribute");
        AssertMissing(await contribute.PostAsync($"drafts/{draft.Str("id")}/validate", new { version = 1 }, null), "manage_submissions");
        AssertMissing(await manage.PostAsync($"submissions/{id}/revisions", revision), "contribute");
        AssertMissing(await manage.PostAsync($"drafts/{draft.Str("id")}/submit", new { version = 1 }), "contribute");
        AssertMissing(await manage.PostAsync("proposals", newStudio), "contribute");
        AssertMissing(await contribute.PostAsync($"submissions/{id}/revisions", revision), "manage_submissions");

        // Contribute and Manage submissions together revise and submit drafts.
        Assert.Equal("revised", (await both.PostAsync($"submissions/{id}/revisions", revision)).Expect(HttpStatusCode.OK).Json.Str("outcome"));
        (await manage.PostAsync($"submissions/{id}/withdraw", new { revision = 2 })).Expect(HttpStatusCode.OK);
        (await both.PostAsync($"drafts/{draft.Str("id")}/submit", new { version = 1 })).Expect(HttpStatusCode.Created);

        // A key never reaches review, moderation, or administration: those live only in the signed-in web app.
        using var everything = await KeyAsync("read", "confirm", "contribute", "manage_submissions");
        foreach (var path in new[] { "/api/web/review/submissions", $"/api/web/review/submissions/{id}", "/api/web/admin/settings", "/api/web/contributions/drafts" })
        {
            using var response = await everything.Http.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"A key reached {path}: {(int)response.StatusCode}.");
        }
        var moderatorKey = new ContributionClient(share, (await mona.CreateApiKeyAsync("Moderator tool", "read", "confirm", "contribute", "manage_submissions")).Secret);
        using (moderatorKey)
        {
            var actions = (await moderatorKey.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json["rights"]!["actions"]!.AsArray()
                .Select(a => a!.Str("action")).ToList();
            // The same sixteen contribution actions as for any member; no decision, moderation, or administration action.
            Assert.Equal(
                ["read_records", "validate_proposal", "submit_proposal", "manage_drafts", "follow_submissions", "reply_to_feedback", "revise_submission",
                    "withdraw_submission", "upload_images", "add_versions", "confirm_matches", "observe_matches", "report_matches", "request_archival", "request_reactivation",
                    "request_reassignment"],
                actions);
            // Another member's submission stays private to its author, also for a Moderator's key.
            (await moderatorKey.GetAsync($"submissions/{id}")).Expect(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    [Trait("Case", "M4-02")]
    public async Task Expiry_revocation_and_demotion_apply_to_the_next_request()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var proposal = ApiItems.Proposal(ApiItems.Create("s", "studio", new { name = "Northwind Pictures" }));

        // Expiry: the key works until its expiry and is unknown afterwards.
        var expiring = await carla.PostAsync<CreatedApiKeyDto>("/api/web/account/api-keys",
            new { name = "Short", permissions = new[] { "read", "contribute" }, expiresAt = share.Clock.GetUtcNow().AddDays(1) });
        using var shortLived = new ContributionClient(share, expiring.Secret);
        (await shortLived.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        share.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        (await shortLived.GetAsync("capabilities")).Expect(HttpStatusCode.Unauthorized);
        (await shortLived.GetAsync("profile/export")).Expect(HttpStatusCode.Unauthorized, "invalid_api_key");

        // Revocation: the next request after the web app revokes the key is refused.
        var revoked = await carla.CreateApiKeyAsync("Revoked", "read", "contribute", "manage_submissions");
        using var revokedClient = new ContributionClient(share, revoked.Secret);
        (await revokedClient.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK);
        using (var delete = await carla.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{revoked.Key.Id}"))
        {
            Assert.True(delete.IsSuccessStatusCode, $"Revoking returned {(int)delete.StatusCode}.");
        }
        (await revokedClient.PostAsync("proposals", proposal)).Expect(HttpStatusCode.Unauthorized);

        // Demotion: the same key keeps only what the new role allows, from the next request on.
        var kept = await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions");
        using var client = new ContributionClient(share, kept.Secret);
        (await client.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK);
        await admin.ChangeRoleAsync(carla.Id(), "reader");
        var capabilities = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("reader", capabilities["member"]!.Str("role"));
        Assert.Equal(["read"], M4ContributionDiscoveryTests.Strings(capabilities["rights"]!["effectivePermissions"]));
        AssertMissing(await client.PostAsync("proposals", proposal), "contribute");
        AssertMissing(await client.GetAsync("drafts"), "manage_submissions");
        (await client.GetAsync("records?type=studio&q=North")).Expect(HttpStatusCode.OK);

        // A promotion never adds a permission the key did not select: a Reader's key keeps Read and Confirm only.
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var readerKey = new ContributionClient(share, (await rhea.CreateApiKeyAsync("Library", "read", "confirm")).Secret);
        await admin.ChangeRoleAsync(rhea.Id(), "trusted_contributor");
        var promoted = (await readerKey.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("trusted_contributor", promoted["member"]!.Str("role"));
        Assert.Equal(["read", "confirm"], M4ContributionDiscoveryTests.Strings(promoted["rights"]!["effectivePermissions"]));
        AssertMissing(await readerKey.PostAsync("proposals", proposal), "contribute");
    }

    private static readonly object NoDetails = new { consent = new { fileSize = false, resolution = false, durationSeconds = false } };

    internal static void AssertMissing(ApiCall call, params string[] missing)
    {
        call.Expect(HttpStatusCode.Forbidden, "insufficient_scope");
        Assert.Equal(missing, M4ContributionDiscoveryTests.Strings(call.Json["details"]!["missingPermissions"]));
    }
}
