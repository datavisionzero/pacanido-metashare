using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data.Migrations;

namespace Metashare.Extended.Tests.Cases;

public sealed class MatchObservationTests(PostgresFixture postgres)
{
    private const string Path = "match-observations";
    private sealed record Item(string VideoId, string VersionId, string Oshash);

    private static async Task<ContributionClient> ClientAsync(TestShare share, MemberClient member, string name = "Source") =>
        new(share, (await member.CreateApiKeyAsync(name, "read", "confirm")).Secret);

    private static string[] Statuses(ApiCall call) =>
        [.. call.Expect(HttpStatusCode.OK).Json["items"]!.AsArray().Select(i => i!.Str("status"))];

    private static async Task<string> ObserveAsync(ContributionClient client, Item item, string operation = "") =>
        Assert.Single(Statuses(await client.PostAsync(Path, new { items = new[] { item } }, operation)));

    [Fact]
    [Trait("Case", "M3-06")]
    public async Task Upgrade_preserves_old_manual_checks_and_withdraws_only_open_disputes()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var w = await M2World.CreateAsync(share);
        var video = (await w.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor" })))["v"];
        var item = new Item(video, await w.Carla.AddVersionAsync(video, HashScenario.Hash(1)), HashScenario.Hash(1));
        await w.Reader.ConfirmAsync(video, item.VersionId);
        await w.Cleo.ConfirmAsync(video, item.VersionId);
        await w.Cleo.ReportAsync(video, item.VersionId, "Wrong release.");
        var migration = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly)
            .Single(s => s.Name.EndsWith("_match_observations.sql", StringComparison.Ordinal));
        // Recreate the old state in which an open report and a counted confirmation could coexist.
        await M2Scenario.ExecuteAsync(share.Database, """
            DROP INDEX hash_reports_member_association_idx;
            ALTER TABLE hash_confirmations DROP COLUMN automatic;
            UPDATE hash_confirmations SET removed_at = NULL, removal_reason = NULL;
            """ + migration.Sql);
        using var reader = await ClientAsync(share, w.Reader);
        using var reporter = await ClientAsync(share, w.Cleo);
        Assert.Equal("already_counted", await ObserveAsync(reader, item));
        Assert.Equal("disputed", await ObserveAsync(reporter, item));
        var version = (await reader.GetAsync($"records/{video}")).Json["versions"]![0]!;
        Assert.True(version["confirmedByYou"]!.GetValue<bool>());
        Assert.Equal(1, version["confirmations"]!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "M3-19")]
    [Trait("Case", "M4-02")]
    public async Task Cleanup_survives_rescans_and_write_restrictions_also_block_replay()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var w = await M2World.CreateAsync(share);
        var video = (await w.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor" })))["v"];
        var item = new Item(video, await w.Carla.AddVersionAsync(video, HashScenario.Hash(1)), HashScenario.Hash(1));
        using var client = await ClientAsync(share, w.Reader);
        var op = ContributionClient.NewOperationKey();
        Assert.Equal("counted", await ObserveAsync(client, item, op));
        const string cleanup = "/api/web/review/members/rhea/hash-contributions";
        var list = await w.Admin.GetAsync<JsonObject>(cleanup);
        var row = Assert.Single(list["confirmations"]!.AsArray())!;
        Assert.True(row["automatic"]!.GetValue<bool>());
        await w.Admin.PostAsync<JsonObject>(cleanup + "/remove", new
        {
            confirmationIds = new[] { row["confirmationId"]!.GetValue<long>() },
            reason = "Invalid observations.",
        });
        Assert.Equal("disputed", await ObserveAsync(client, item));
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await w.Admin.PublishDocumentAsync("community_rules", "# Rules", "read_only");
        var actions = (await client.GetAsync("capabilities")).Json["rights"]!["actions"]!.AsArray();
        Assert.False(actions.Single(a => a!.Str("action") == "observe_matches")!["allowed"]!.GetValue<bool>());
        var body = new { items = new[] { item } };
        (await client.PostAsync(Path, body, op)).Expect(HttpStatusCode.Forbidden, "acknowledgment_required");
        await w.Admin.SuspendAsync(w.Reader.Id(), new { });
        (await client.PostAsync(Path, body)).Expect(HttpStatusCode.Forbidden, "account_suspended");
        Assert.Equal(0, await HashScenario.CountedConfirmationsAsync(share, row["associationId"]!.GetValue<long>()));
    }

    [Fact]
    [Trait("Case", "M3-06")]
    [Trait("Case", "M4-01")]
    public async Task Independent_sources_change_confidence_and_snapshot_once_per_member_even_across_retries_and_keys()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var w = await M2World.CreateAsync(share);
        await w.Admin.SetMinimumConfirmationsAsync(2);
        var video = (await w.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor" })))["v"];
        const string hash = "0123456789abcdef";
        var item = new Item(video, await w.Carla.AddVersionAsync(video, hash), hash);
        using var supplier = await ClientAsync(share, w.Carla);
        using var first = await ClientAsync(share, w.Reader);
        using var next = await ClientAsync(share, w.Reader, "Replacement");
        using var second = await ClientAsync(share, w.Cleo);
        async Task<JsonNode> Snapshot() => (await first.PostAsync("records/batch", new { items = new[] { video } }, null))
            .Expect(HttpStatusCode.OK).Json["items"]![0]!;
        var before = await Snapshot();
        Assert.Equal(item.VersionId, before["versions"]![0]!.Str("id"));
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(first.Http, hash));
        Assert.Equal("own_match", await ObserveAsync(supplier, item));
        Assert.Equal(before.Str("changeToken"), (await Snapshot()).Str("changeToken"));

        var op = ContributionClient.NewOperationKey();
        var body = new { items = new[] { item } };
        var calls = await Task.WhenAll(first.PostAsync(Path, body, op), next.PostAsync(Path, body, op));
        Assert.All(calls, c => Assert.Equal(["counted"], Statuses(c)));
        Assert.Single(calls, c => c.Header("Idempotency-Replayed") == "true");
        (await next.PostAsync(Path, new { items = new[] { item with { Oshash = HashScenario.Hash(26) } } }, op))
            .Expect(HttpStatusCode.Conflict, "idempotency_key_reused");
        var one = await Snapshot();
        Assert.NotEqual(before.Str("changeToken"), one.Str("changeToken"));
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(first.Http, hash));
        Assert.Equal("already_counted", await ObserveAsync(next, item));
        Assert.Equal(one.Str("changeToken"), (await Snapshot()).Str("changeToken"));
        var race = await Task.WhenAll(ObserveAsync(second, item), ObserveAsync(second, item));
        Assert.Equal(["already_counted", "counted"], race.Order(StringComparer.Ordinal));
        var two = await Snapshot();
        Assert.NotEqual(one.Str("changeToken"), two.Str("changeToken"));
        Assert.Equal(2, two["versions"]![0]!["confirmations"]!.GetValue<int>());
        Assert.Equal(2, two["versions"]![0]!["automaticObservations"]!.GetValue<int>());
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(first.Http, hash));
        var detail = (await first.GetAsync($"records/{video}")).Json["versions"]![0]!;
        Assert.True(detail["observedByYou"]!.GetValue<bool>());
        Assert.False(detail["confirmedByYou"]!.GetValue<bool>());

        await w.Reader.ConfirmAsync(video, item.VersionId);
        Assert.Equal("already_counted", await ObserveAsync(next, item));
        var manual = await Snapshot();
        Assert.Equal(2, manual["versions"]![0]!["confirmations"]!.GetValue<int>());
        Assert.Equal(1, manual["versions"]![0]!["automaticObservations"]!.GetValue<int>());
        Assert.NotEqual(two.Str("changeToken"), manual.Str("changeToken"));

        var trusted = new Item(video, await w.Admin.AddVersionAsync(video, HashScenario.Hash(2)), HashScenario.Hash(2));
        await w.Reader.ConfirmAsync(video, trusted.VersionId);
        Assert.Equal("already_counted", await ObserveAsync(first, trusted));
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(first.Http, trusted.Oshash));
    }

    [Fact]
    [Trait("Case", "M3-07")]
    public async Task Reports_and_claims_withdraw_only_the_callers_evidence_even_when_a_scan_races()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var w = await M2World.CreateAsync(share);
        await w.Admin.SetMinimumConfirmationsAsync(2);
        var ids = await w.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Harbor" }),
            M2Scenario.Create("b", "video", new { title = "Hills" }));
        var hash = HashScenario.Hash(3);
        var item = new Item(ids["a"], await w.Carla.AddVersionAsync(ids["a"], hash), hash);
        using var first = await ClientAsync(share, w.Reader);
        using var second = await ClientAsync(share, w.Cleo);
        var association = await HashScenario.LiveAssociationAsync(share, hash);
        var op = ContributionClient.NewOperationKey();
        Assert.Equal("counted", await ObserveAsync(first, item, op));
        Assert.Equal("counted", await ObserveAsync(second, item));
        await Task.WhenAll(ObserveAsync(first, item), w.Reader.ReportAsync(item.VideoId, item.VersionId, "Wrong cut.", ids["b"]));
        Assert.Equal("disputed", await ObserveAsync(first, item));
        Assert.Equal("counted", await ObserveAsync(first, item, op));
        Assert.Equal(1, await HashScenario.CountedConfirmationsAsync(share, association));
        Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(first.Http, hash));
        var review = await w.Admin.ReportedMatchAsync(association);
        Assert.Equal(1, review["automaticObservations"]!.GetValue<int>());
        Assert.Equal(1, review["confirmations"]!.GetValue<int>());
        (await first.PostAsync($"videos/{item.VideoId}/versions/{item.VersionId}/confirmations",
            new { consent = new { fileSize = false, resolution = false, durationSeconds = false } })).Expect(HttpStatusCode.Conflict, "match_disputed");
        await w.Admin.DecideAsync(association, new { decision = "dismiss", reason = "This release matches." });
        Assert.Equal("disputed", await ObserveAsync(first, item));
        await w.Reader.ConfirmAsync(item.VideoId, item.VersionId);
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(first.Http, hash));
        var conflict = await w.Cleo.AddVersionAsync(ids["b"], new { oshash = hash });
        Assert.Equal(HttpStatusCode.Conflict, conflict.Item1);
        Assert.Equal("disputed", await ObserveAsync(second, item));
        Assert.Equal(1, await HashScenario.CountedConfirmationsAsync(share, association));
    }

    [Fact]
    [Trait("Case", "M3-07")]
    [Trait("Case", "M3-09")]
    public async Task Hidden_archived_blocked_unknown_and_reassigned_matches_are_indistinguishable()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var w = await M2World.CreateAsync(share);
        var ids = await w.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Harbor" }),
            M2Scenario.Create("b", "video", new { title = "Hills" }), M2Scenario.Create("c", "video", new { title = "Pier" }));
        async Task<Item> Add(string video, int n) => new(video, await w.Carla.AddVersionAsync(video, HashScenario.Hash(n)), HashScenario.Hash(n));
        var hidden = await Add(ids["c"], 1);
        var blocked = await Add(ids["a"], 2);
        var moved = await Add(ids["a"], 3);
        var valid = await Add(ids["a"], 4);
        using var client = await ClientAsync(share, w.Reader);
        await w.Admin.DecideAsync((await w.Cleo.ReportFieldAsync(hidden.VideoId, "title")).Str("subjectKey"), "hide");
        await w.Cleo.ReportAsync(blocked.VideoId, blocked.VersionId, "Collision.");
        await w.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, blocked.Oshash),
            new { decision = "block", reason = "Ambiguous.", expectArchival = false });
        await w.Cleo.ReportAsync(moved.VideoId, moved.VersionId, "Another video.");
        var race = ObserveAsync(client, moved);
        var result = await w.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, moved.Oshash),
            new { decision = "reassign", targetVideoId = ids["b"], reason = "Wrong title.", expectArchival = false });
        Assert.Contains(await race, new[] { "counted", "unavailable" });
        var newId = await HashScenario.LiveAssociationAsync(share, moved.Oshash);
        Assert.Equal(0, await HashScenario.CountedConfirmationsAsync(share, newId));
        var unknown = valid with { Oshash = HashScenario.Hash(77) };
        var batch = new[] { hidden, valid, blocked, moved, unknown, valid with { VersionId = moved.VersionId }, valid with { VideoId = ids["b"] }, valid };
        var call = await client.PostAsync(Path, new { items = batch });
        Assert.Equal(["unavailable", "counted", "unavailable", "unavailable", "unavailable", "unavailable", "unavailable", "already_counted"], Statuses(call));
        Assert.All(call.Json["items"]!.AsArray(), row => Assert.Single(row!.AsObject()));
        var receipts = await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT string_agg(row_to_json(r)::text, ' ') FROM api_operation_receipts r");
        Assert.False(receipts!.Contains(unknown.Oshash, StringComparison.Ordinal));
        var current = new Item(ids["b"], result.Str("newVersionId"), moved.Oshash);
        Assert.Equal("counted", await ObserveAsync(client, current));
        await w.Admin.ArchiveAsync(ids["b"], "Archive the upload.");
        Assert.Equal("unavailable", await ObserveAsync(client, current));
    }

    [Fact]
    [Trait("Case", "M4-02")]
    [Trait("Case", "M4-03")]
    public async Task Discovery_validation_revocation_and_daily_limits_apply_to_batches_and_replays()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var w = await M2World.CreateAsync(share);
        var video = (await w.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Harbor" })))["v"];
        var item = new Item(video, await w.Carla.AddVersionAsync(video, HashScenario.Hash(1)), HashScenario.Hash(1));
        var key = await w.Reader.CreateApiKeyAsync("Source", "read", "confirm");
        using var client = new ContributionClient(share, key.Secret);
        using var read = new ContributionClient(share, (await w.Reader.CreateApiKeyAsync("Read", "read")).Secret);
        static async Task<bool> Allowed(ContributionClient c) => (await c.GetAsync("capabilities")).Json["rights"]!["actions"]!
            .AsArray().Single(a => a!.Str("action") == "observe_matches")!["allowed"]!.GetValue<bool>();
        Assert.False(await Allowed(read));
        Assert.True(await Allowed(client));
        var body = new { items = Enumerable.Repeat(item, 50).ToArray() };
        (await read.PostAsync(Path, body)).Expect(HttpStatusCode.Forbidden, "insufficient_scope");
        (await client.PostAsync(Path, body, null)).Expect(HttpStatusCode.BadRequest, "idempotency_key_required");
        foreach (var invalid in new object[] { Array.Empty<Item>(), Enumerable.Repeat(item, 51), new object?[] { null },
            new[] { item, item with { Oshash = "A123456789ABCDEF" } }, new[] { new { item.VideoId, item.VersionId, item.Oshash, fileSize = 1 } } })
        {
            (await client.PostAsync(Path, new { items = invalid })).Expect(HttpStatusCode.BadRequest, "invalid_request");
        }
        (await client.PostAsync(Path, """{"items":[],"items":[]}""")).Expect(HttpStatusCode.BadRequest, "invalid_request");
        var op = ContributionClient.NewOperationKey();
        var first = await client.PostAsync(Path, body, op);
        var statuses = Statuses(first);
        Assert.Equal(50, statuses.Length);
        Assert.Equal("counted", statuses[0]);
        Assert.All(statuses.Skip(1), s => Assert.Equal("already_counted", s));
        using var delete = await w.Reader.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{key.Key.Id}");
        Assert.True(delete.IsSuccessStatusCode);
        (await client.PostAsync(Path, body, op)).Expect(HttpStatusCode.Unauthorized, "invalid_api_key");
        (await read.PostAsync(Path, body, op)).Expect(HttpStatusCode.Forbidden, "insufficient_scope");
        using var replacement = await ClientAsync(share, w.Reader, "Replacement");
        var usage = await w.Reader.GetAsync<ApiUsageDto>("/api/web/account/api-usage");
        await w.Admin.UpdateSettingsAsync(new JsonObject { ["api.daily_limit.reader"] = usage.Used + 1 });
        Assert.Equal("true", (await replacement.PostAsync(Path, body, op)).Expect(HttpStatusCode.OK).Header("Idempotency-Replayed"));
        (await replacement.PostAsync(Path, body)).Expect(HttpStatusCode.TooManyRequests, "daily_limit_reached");
    }
}
