using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Profiles;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

public sealed class M4ProfileExportTests(PostgresFixture postgres)
{
    private const string Export = "profile/export";

    [Fact]
    [Trait("Case", "M3-03")]
    [Trait("Case", "M4-01")]
    public async Task A_reader_downloads_the_same_published_file_across_drafts_revisions_and_switches()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var server = new ContributionClient(share, (await reader.CreateApiKeyAsync("Server", "read")).Secret);
        string? shareId = null;

        async Task<JsonObject> DownloadAsync(string id, int? revision, JsonObject definition)
        {
            var discovery = (await server.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
            shareId ??= discovery.Str("shareId");
            Assert.True(Guid.TryParse(shareId, out _));
            Assert.Equal(shareId, discovery.Str("shareId"));
            var profile = discovery["profile"]!;
            Assert.True(profile["exportAvailable"]!.GetValue<bool>());
            Assert.Equal(id, profile.Str("id"));
            Assert.Equal(revision, profile["revision"]?.GetValue<int>());
            Assert.Equal(revision is null, profile["standard"]!.GetValue<bool>());

            var source = await ProfileScenario.CapabilitiesAsync(server.Http);
            Assert.Equal(revision is null ? "*" : id, Assert.Single(source["profiles"]!.AsArray())!.GetValue<string>());
            Assert.Equal(revision, source["profileRevisions"]?[id]?.GetValue<int>());
            Assert.False(source.ContainsKey("exportAvailable"));

            var download = (await server.GetAsync(Export)).Expect(HttpStatusCode.OK);
            Assert.Equal("application/json", download.MediaType);
            Assert.Null(download.Headers.Location);
            Assert.True(download.Headers.CacheControl?.NoStore);
            using var web = await reader.SendAsync(HttpMethod.Get, "/api/web/profile/export");
            Assert.Equal(HttpStatusCode.OK, web.StatusCode);
            Assert.Equal(await web.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken), download.Bytes);
            var file = download.Json;
            Assert.Equal(id, file.Str("id"));
            Assert.Equal(profile.Str("name"), file.Str("name"));
            Assert.Equal(revision.HasValue, file.ContainsKey("publisherRevision"));
            Assert.Equal(revision, file["publisherRevision"]?.GetValue<int>());
            Assert.True(JsonNode.DeepEquals(definition, file["definition"]));
            Assert.False(file.ContainsKey("requirements"));
            return file;
        }

        var standard = await DownloadAsync(StandardProfile.Id, null, StandardProfile.Definition());
        var draft = await admin.StartProfileDraftAsync();
        var id = draft.Str("profileId");
        var definition = ProfileScenario.FilmDefinition();
        definition["labels"]!["credits.Actor"] = "Performers";
        var saved = await admin.SaveProfileDraftAsync(new { version = ProfileScenario.Version(draft), name = "Film archive", definition });
        Assert.True(JsonNode.DeepEquals(standard, await DownloadAsync(StandardProfile.Id, null, StandardProfile.Definition())));
        await admin.PublishProfileDraftAsync(ProfileScenario.Version(saved));
        await admin.SetRequirementsAsync(new JsonObject { ["video"] = new JsonArray("studioIds") });
        var first = await DownloadAsync(id, 1, definition);

        var edit = await admin.StartProfileDraftAsync();
        var next = definition.DeepClone().AsObject();
        next["codes"]!["people.genderId"]!["2"]!["deprecated"] = true;
        next["labels"]!["videos.title"] = "Film title";
        var changed = await admin.SaveProfileDraftAsync(new { version = ProfileScenario.Version(edit), name = "Updated archive", definition = next });
        await admin.PreviewProfileAsync(ProfileScenario.Version(changed));
        Assert.True(JsonNode.DeepEquals(first, await DownloadAsync(id, 1, definition)));
        await admin.PublishProfileDraftAsync(ProfileScenario.Version(changed));
        Assert.Equal("Updated archive", (await DownloadAsync(id, 2, next)).Str("name"));

        // A name change updates the file without changing the definition revision.
        var renamed = new string('A', 99) + "e\u0301";
        await admin.PublishProfileAsync(next, name: renamed);
        Assert.Equal(renamed, (await DownloadAsync(id, 2, next)).Str("name"));

        var other = await admin.PublishProfileAsync(definition, mode: "customize", name: "Another archive");
        Assert.NotEqual(id, other.Str("id"));
        await DownloadAsync(other.Str("id"), 1, definition);
        var reset = await admin.StartProfileDraftAsync("standard");
        await admin.PublishProfileDraftAsync(ProfileScenario.Version(reset));
        Assert.True(JsonNode.DeepEquals(standard, await DownloadAsync(StandardProfile.Id, null, StandardProfile.Definition())));
    }

    [Fact]
    [Trait("Case", "M4-02")]
    [Trait("Case", "M4-03")]
    public async Task The_export_checks_current_read_access_and_charges_the_shared_allowance_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        using var anonymous = new ContributionClient(share.NewApiClient(null));
        (await anonymous.GetAsync(Export)).Expect(HttpStatusCode.Unauthorized, "authentication_required");
        using var invalid = new ContributionClient(share, "not-a-key");
        (await invalid.GetAsync(Export)).Expect(HttpStatusCode.Unauthorized, "invalid_api_key");

        using var confirm = new ContributionClient(share, (await reader.CreateApiKeyAsync("Feedback", "confirm")).Secret);
        var limited = (await confirm.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        Assert.False(limited.Json["profile"]!["exportAvailable"]!.GetValue<bool>());
        M4ContributionPermissionTests.AssertMissing(await confirm.GetAsync(Export), "read");
        var key = await reader.CreateApiKeyAsync("Server", "read");
        using var server = new ContributionClient(share, key.Secret);
        await admin.UpdateSettingsAsync(new JsonObject { ["api.daily_limit.reader"] = 4 });
        Assert.Equal("1", (await server.GetAsync(Export)).Expect(HttpStatusCode.OK).Header("X-RateLimit-Remaining"));
        var last = (await server.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        Assert.Equal("0", last.Header("X-RateLimit-Remaining"));
        Assert.Equal(0, last.Json["dailyRequests"]!["remaining"]!.GetValue<int>());
        // The flag is the key's right to the export. The used allowance shows in the headers and in the 429.
        Assert.True(last.Json["profile"]!["exportAvailable"]!.GetValue<bool>());
        var exhausted = (await server.GetAsync(Export)).Expect(HttpStatusCode.TooManyRequests, "daily_limit_reached");
        Assert.True(exhausted.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal(4, await M4ContributionFailureTests.UsedAsync(share));
        await admin.UpdateSettingsAsync(new JsonObject { ["api.daily_limit.reader"] = 0 });
        (await server.GetAsync(Export)).Expect(HttpStatusCode.Forbidden, "api_access_disabled");
        await admin.UpdateSettingsAsync(new JsonObject { ["api.daily_limit.reader"] = 100 });
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.PublishDocumentAsync("community_rules", "# Rules", "read_only");
        var restricted = (await server.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        Assert.True(restricted.Json["profile"]!["exportAvailable"]!.GetValue<bool>());
        (await server.GetAsync(Export)).Expect(HttpStatusCode.OK);
        await reader.AcknowledgeAsync("community_rules", 1);
        await admin.AcknowledgeAsync("community_rules", 1);
        await admin.SuspendAsync(reader.Id(), new { until = share.Clock.GetUtcNow().AddDays(2) });
        (await server.GetAsync(Export)).Expect(HttpStatusCode.Forbidden, "account_suspended");
        await admin.LiftSuspensionAsync(reader.Id());
        (await server.GetAsync(Export)).Expect(HttpStatusCode.OK);
        await reader.SignInAsync("rhea");
        using var revoked = await reader.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{key.Key.Id}");
        Assert.True(revoked.IsSuccessStatusCode);
        (await server.GetAsync(Export)).Expect(HttpStatusCode.Unauthorized, "invalid_api_key");
    }
}
