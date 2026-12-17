using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

public sealed class M4ReadExtensionTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private static async Task<JsonArray> ReadAsync(ContributionClient client, string path, params object[] items)
    {
        var call = (await client.PostAsync("records/" + path, new { items }, null)).Expect(HttpStatusCode.OK);
        Assert.True(call.Headers.CacheControl?.NoStore);
        return call.Json["items"]!.AsArray();
    }

    private sealed record Snapshot(string Id, int Revision, string ChangeToken, string ReadProof);

    private static Snapshot Known(JsonNode item) =>
        new(item.Str("id"), item["revision"]!.GetValue<int>(), item.Str("changeToken"), item.Str("readProof"));

    private static void StatusOnly(JsonNode? item, string id, string status = "missing")
    {
        Assert.Equal(2, item!.AsObject().Count);
        Assert.Equal((id, status), (item.Str("id"), item.Str("status")));
    }

    [Fact]
    [Trait("Case", "M4-02")]
    [Trait("Case", "M4-03")]
    public async Task Only_the_original_Read_key_can_prove_the_exact_snapshot_across_restart_and_only_for_its_own_item()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v", "video", new { title = "Rain" }),
            M2Scenario.Create("s", "studio", new { name = "Harbor" }));
        var id = ids["v"];
        var key = await world.Reader.CreateApiKeyAsync("Library", "read");
        var replacement = await world.Reader.CreateApiKeyAsync("Replacement", "read");
        var other = await world.Carla.CreateApiKeyAsync("Library", "read");
        var editor = await world.Cleo.CreateApiKeyAsync("Editor", "contribute");
        using var initial = new ContributionClient(share, key.Secret);
        var discovery = (await initial.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.True(discovery["recordReadProof"]!.GetValue<bool>());
        Assert.False(discovery["studioLogoArtwork"]!.GetValue<bool>());
        var legacy = (await ReadAsync(initial, "batch", id))[0]!;
        Assert.Null(legacy["readProof"]);
        initial.Http.DefaultRequestHeaders.Add("Prefer", "return=representation");
        Assert.True(JsonNode.DeepEquals(legacy, (await ReadAsync(initial, "batch", id))[0]));
        initial.Http.DefaultRequestHeaders.Add("Prefer", "include-read-proof");
        var before = await M4ContributionFailureTests.UsedAsync(share);
        var known = Known((await ReadAsync(initial, "batch", id))[0]!);
        Assert.Equal(legacy.Str("changeToken"), known.ChangeToken);
        Assert.Equal(before + 1, await M4ContributionFailureTests.UsedAsync(share));
        Assert.Equal("unchanged", (await ReadAsync(initial, "changes", known))[0]!.Str("status"));
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(id, "video", 1, new { title = "Spring Rain" }));
        await world.Admin.ArchiveAsync(id);
        await world.Admin.ArchiveAsync(ids["s"]);
        await share.RestartAsync();

        using var reader = new ContributionClient(share, key.Secret);
        var count = await M4ContributionFailureTests.UsedAsync(share);
        var proof = known.ReadProof;
        var bad = proof[..55] + (proof[55] == 'A' ? "B" : "A") + proof[56..];
        var results = await ReadAsync(reader, "changes", known, known with { ReadProof = bad },
            known with { ReadProof = "?" }, known with { ReadProof = new string('a', 513) },
            known with { Revision = 2 }, known with { ChangeToken = new string('b', 43) },
            new { id, known.Revision, known.ChangeToken }, new { id, known.Revision, known.ReadProof },
            known with { Id = ids["s"] }, known with { Id = "nosuchrecord0001" });
        Assert.Equal(count + 1, await M4ContributionFailureTests.UsedAsync(share));
        StatusOnly(results[0], id, "archived");
        Assert.All(results.Skip(1).Take(7), i => StatusOnly(i, id));
        StatusOnly(results[8], ids["s"]);
        StatusOnly(results[9], "nosuchrecord0001");
        StatusOnly((await ReadAsync(reader, "batch", id))[0], id);
        (await reader.GetAsync($"archived-records/{id}")).Expect(HttpStatusCode.Forbidden);
        foreach (var secret in new[] { replacement.Secret, other.Secret })
        {
            using var foreign = new ContributionClient(share, secret);
            StatusOnly((await ReadAsync(foreign, "changes", known))[0], id);
        }
        using var contributor = new ContributionClient(share, editor.Secret);
        StatusOnly((await ReadAsync(contributor, "changes", new { id, revision = 1 }))[0], id, "archived");
        await M2Scenario.ExecuteAsync(share.Database, "UPDATE setup_state SET share_id = gen_random_uuid()");
        StatusOnly((await ReadAsync(reader, "changes", known))[0], id);
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE setup_state SET share_id = '{discovery.Str("shareId")}'");
        StatusOnly((await ReadAsync(reader, "changes", known))[0], id, "archived");
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE api_keys SET permissions = ARRAY['confirm'] WHERE id = '{key.Key.Id}'");
        Assert.False((await reader.GetAsync("capabilities")).Json["recordReadProof"]!.GetValue<bool>());
        StatusOnly((await ReadAsync(reader, "changes", known))[0], id);
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE api_keys SET revoked_at = now() WHERE id = '{key.Key.Id}'");
        (await reader.PostAsync("records/changes", new { items = new[] { known } }, null)).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    [Trait("Case", "M4-02")]
    [Trait("Case", "M4-13")]
    public async Task Proof_never_exposes_withheld_or_deleted_records_and_reactivation_restores_normal_comparisons()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "studio", new { name = "West" }),
            M2Scenario.Create("b", "studio", new { name = "North" }),
            M2Scenario.Create("c", "studio", new { name = "South" }));
        using var reader = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Library", "read")).Secret);
        using var confirm = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Feedback", "confirm")).Secret);
        reader.Http.DefaultRequestHeaders.Add("Prefer", "include-read-proof");
        confirm.Http.DefaultRequestHeaders.Add("Prefer", "include-read-proof");
        Assert.Null((await ReadAsync(confirm, "batch", ids["a"]))[0]!["readProof"]);
        var rows = await ReadAsync(reader, "batch", ids["a"], ids["b"], ids["c"]);
        var (a, b, c) = (Known(rows[0]!), Known(rows[1]!), Known(rows[2]!));
        await world.Admin.DecideAsync((await world.Reader.ReportFieldAsync(b.Id, "name")).Str("subjectKey"), "hide");
        StatusOnly((await ReadAsync(reader, "batch", b.Id))[0], b.Id);
        await world.Admin.ArchiveAsync(b.Id);
        await world.Admin.ArchiveAsync(a.Id);
        await world.Admin.SetRetentionDaysAsync(1);
        await world.Admin.ArchiveAsync(c.Id);
        var archived = await ReadAsync(reader, "changes", a, b, c);
        StatusOnly(archived[0], a.Id, "archived");
        StatusOnly(archived[1], b.Id);
        StatusOnly(archived[2], c.Id, "archived");
        await world.Admin.ReactivateAsync(a.Id);
        share.Clock.Advance(TimeSpan.FromDays(2));
        await share.RunDueActionsAsync();
        Assert.Equal("deleted", await HashScenario.RecordStateAsync(share, c.Id));
        var after = await ReadAsync(reader, "changes", a, b, c);
        Assert.Equal("changed", after[0]!.Str("status"));
        StatusOnly(after[1], b.Id);
        StatusOnly(after[2], c.Id);
        var refreshed = Known((await ReadAsync(reader, "batch", a.Id))[0]!);
        Assert.Equal("unchanged", (await ReadAsync(reader, "changes", refreshed))[0]!.Str("status"));
    }

    [Fact]
    [Trait("Case", "M4-03")]
    [Trait("Case", "M4-04")]
    [Trait("Case", "M4-07")]
    public async Task Studio_logo_delivery_checks_the_current_use_before_cache_validation_and_tracks_visible_changes()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        await admin.SetArtworkAsync(true);
        var key = await world.Reader.CreateApiKeyAsync("Library", "read");
        using var reader = new ContributionClient(share, key.Secret);
        using var confirm = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Feedback", "confirm")).Secret);
        using var anonymous = share.NewApiClient(null);
        async Task<bool> AdvertisedAsync(ContributionClient client) =>
            (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json["studioLogoArtwork"]!.GetValue<bool>();
        Assert.True(await AdvertisedAsync(reader));
        Assert.False(await AdvertisedAsync(confirm));
        var bytes = TestImages.Png(320, 160);
        var logo = (await admin.UploadAsync(bytes, "logo")).Id;
        var draft = (await world.Carla.UploadAsync(bytes, "logo")).Id;
        await world.Carla.CreateDraftAsync(M2Scenario.Create("s", "studio", new { name = "Private", logoImageId = draft }));
        var id = (await admin.PublishDirectlyAsync(M2Scenario.Create("s", "studio", new { name = "Bay", logoImageId = logo })))["s"];
        async Task<Snapshot> BatchAsync(string? expected)
        {
            var item = (await ReadAsync(reader, "batch", id))[0]!;
            Assert.Equal(expected, item["document"]!["logoImageId"]?.GetValue<string>());
            return Known(item);
        }

        reader.Http.DefaultRequestHeaders.Add("Prefer", "include-read-proof");
        var original = await BatchAsync(logo);
        Assert.Equal(original.ChangeToken, (await BatchAsync(logo)).ChangeToken);
        var before = await M4ContributionFailureTests.UsedAsync(share);
        using var response = await reader.Http.GetAsync($"v1/artwork/{logo}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType!.MediaType);
        Assert.Null(response.Headers.Location);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoCache);
        var etag = response.Headers.ETag!;
        Assert.Equal((320, 160), TestImages.SizeOf(await response.Content.ReadAsByteArrayAsync()));

        async Task CheckAsync(string image, HttpStatusCode expected, HttpClient? client = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"v1/artwork/{image}");
            request.Headers.IfNoneMatch.Add(etag);
            using var result = await (client ?? reader.Http).SendAsync(request);
            Assert.Equal(expected, result.StatusCode);
            if (!result.IsSuccessStatusCode && expected != HttpStatusCode.NotModified)
            {
                Assert.True(result.Headers.CacheControl?.NoStore);
                Assert.Null(result.Headers.ETag);
            }
        }

        await CheckAsync(logo, HttpStatusCode.NotModified);
        await CheckAsync(logo, HttpStatusCode.Unauthorized, anonymous);
        await CheckAsync(logo, HttpStatusCode.Forbidden, confirm.Http);
        await CheckAsync(draft, HttpStatusCode.NotFound);
        Assert.Equal(before + 4, await M4ContributionFailureTests.UsedAsync(share));
        await admin.SetVisibilityAsync(logo, hidden: true);
        await CheckAsync(logo, HttpStatusCode.NotFound);
        var hidden = await BatchAsync(null);
        Assert.Equal(original.Revision, hidden.Revision);
        Assert.NotEqual(original.ChangeToken, hidden.ChangeToken);
        Assert.Equal("changed", (await ReadAsync(reader, "changes", original))[0]!.Str("status"));
        await admin.SetVisibilityAsync(logo, hidden: false);
        await admin.SetArtworkAsync(false);
        Assert.False(await AdvertisedAsync(reader));
        await CheckAsync(logo, HttpStatusCode.NotFound);
        Assert.Equal(hidden.ChangeToken, (await BatchAsync(null)).ChangeToken);
        await admin.SetArtworkAsync(true);
        Assert.Equal(original.ChangeToken, (await BatchAsync(logo)).ChangeToken);

        var replacement = (await admin.UploadAsync(TestImages.Png(250, 150), "logo")).Id;
        await admin.PublishDirectlyAsync(M2Scenario.Edit(id, "studio", 1, new { name = "Bay", logoImageId = replacement }));
        await CheckAsync(logo, HttpStatusCode.NotFound);
        await CheckAsync(replacement, HttpStatusCode.OK);
        var changed = await BatchAsync(replacement);
        Assert.NotEqual(original.ChangeToken, changed.ChangeToken);
        Assert.Equal("changed", (await ReadAsync(reader, "changes", original))[0]!.Str("status"));
        await admin.ArchiveAsync(id);
        await CheckAsync(replacement, HttpStatusCode.NotFound);
        StatusOnly((await ReadAsync(reader, "changes", changed))[0], id, "archived");
        await admin.ReactivateAsync(id);
        await CheckAsync(replacement, HttpStatusCode.OK);
        var restored = await BatchAsync(replacement);
        await admin.PublishDirectlyAsync(M2Scenario.Edit(id, "studio", restored.Revision, new { name = "Bay" }));
        Assert.NotEqual(restored.ChangeToken, (await BatchAsync(null)).ChangeToken);
        Assert.Equal("changed", (await ReadAsync(reader, "changes", restored))[0]!.Str("status"));
        await CheckAsync(replacement, HttpStatusCode.NotFound);

        var second = (await admin.UploadAsync(bytes, "logo")).Id;
        var another = (await admin.PublishDirectlyAsync(M2Scenario.Create("t", "studio", new { name = "Point", logoImageId = second })))["t"];
        await CheckAsync(second, HttpStatusCode.NotModified);
        await admin.DecideAsync((await world.Reader.ReportRecordAsync(another)).Str("subjectKey"), "hide");
        await CheckAsync(second, HttpStatusCode.NotFound);
        await M4ContributionFailureTests.SetLimitAsync(admin, "reader", await M4ContributionFailureTests.UsedAsync(share));
        await CheckAsync(second, HttpStatusCode.TooManyRequests);
        using var revoked = await world.Reader.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{key.Key.Id}");
        Assert.True(revoked.IsSuccessStatusCode);
        await CheckAsync(second, HttpStatusCode.Unauthorized);
    }
}
