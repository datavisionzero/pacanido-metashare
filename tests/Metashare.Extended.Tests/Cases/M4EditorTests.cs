using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Data.Migrations;

namespace Metashare.Extended.Tests.Cases;

public sealed class M4EditorTests(PostgresFixture postgres)
{
    private static async Task<JsonArray> ReadAsync(ContributionClient client, string path, params object[] items) =>
        (await client.PostAsync("records/" + path, new { items }, null)).Expect(HttpStatusCode.OK).Json["items"]!.AsArray();

    [Fact]
    [Trait("Case", "M2-11")]
    public async Task Different_episode_numbers_do_not_require_an_explanation_but_aliases_and_hashes_still_count()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        const string title = "Series 561 - North-Shore";
        const string alias = "Coastal Walk";
        var holder = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video",
            new { title = "Series 585 - North-Shore", alternativeTitles = new[] { alias } })))["v"];
        var hash = HashScenario.Hash(4311);
        await world.Carla.AddVersionAsync(holder, hash);
        using var client = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Editor", "contribute")).Secret);

        async Task<JsonNode> ValidateAsync(object document, params object[] versions) =>
            (await client.PostAsync("proposals/validate", ApiItems.Proposal(ApiItems.Create("new-video", "video", document, versions)), null))
                .Expect(HttpStatusCode.OK).Json;

        var distinct = await ValidateAsync(new { title });
        Assert.Empty(distinct["duplicates"]!.AsArray());
        Assert.True(distinct["valid"]!.GetValue<bool>());

        var duplicate = await ValidateAsync(new { title, alternativeTitles = new[] { alias } });
        var flag = Assert.Single(duplicate["duplicates"]!.AsArray())!;
        Assert.True(flag["explanationRequired"]!.GetValue<bool>());
        Assert.Equal("explanation_required", Assert.Single(duplicate["errors"]!.AsArray())!.Str("code"));
        var match = Assert.Single(flag["matches"]!.AsArray())!;
        Assert.Equal((holder, alias, "exact"), (match.Str("recordId"), match.Str("matchedName"), match.Str("strength")));

        var conflict = await ValidateAsync(new { title }, new { oshash = hash });
        Assert.Empty(conflict["duplicates"]!.AsArray());
        Assert.Equal("hash_conflict", Assert.Single(conflict["errors"]!.AsArray())!.Str("code"));

        await world.Admin.ArchiveAsync(holder);
        const string pending = "Series 562 - North-Shore";
        await world.Carla.SubmitForReviewAsync(M2Scenario.Create("v", "video", new { title = pending }));
        Assert.Empty((await ValidateAsync(new { title }))["duplicates"]!.AsArray());
        var exact = await ValidateAsync(new { title = pending });
        var pendingFlag = Assert.Single(exact["duplicates"]!.AsArray())!;
        Assert.Equal("pending_submission", Assert.Single(pendingFlag["matches"]!.AsArray())!.Str("kind"));
    }

    [Fact]
    [Trait("Case", "M4-02")]
    public async Task Repeated_checks_leave_reports_notifications_and_work_untouched_until_an_explicit_report()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var holder = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "The Crossing" })))["v"];
        var hash = HashScenario.Hash(4310);
        var version = await world.Carla.AddVersionAsync(holder, hash);
        using var client = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Editor", "confirm", "contribute", "manage_submissions")).Secret);
        var proposal = ApiItems.Proposal(ApiItems.Create("clip", "video", new { title = "Fog" }, new { oshash = hash }));
        var draft = (await client.PostAsync("drafts", proposal)).Expect(HttpStatusCode.Created).Json.Str("id");
        var submission = (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("new", "video", new { title = "Winter" }))))
            .Expect(HttpStatusCode.Created).SubmissionId();
        var checks = new (string Path, object Body)[]
        {
            ("proposals/validate", proposal),
            ($"drafts/{draft}/validate", new { version = 1 }),
            ($"submissions/{submission}/validate", new { revision = 1, items = new[] { new { @ref = "new", versions = new[] { new { oshash = hash } } } } }),
        };

        Task<string?> State() => DatabaseSnapshot.ScalarAsync<string>(share.Database, """
            SELECT concat_ws('|', (SELECT count(*) FROM notifications), (SELECT count(*) FROM api_operation_receipts),
              (SELECT count(*) FROM record_locks), (SELECT count(*) FROM submissions), (SELECT count(*) FROM drafts),
              (SELECT string_agg(xmin::text, ',') FROM hash_reports))
            """);
        for (var pass = 0; pass < 3; pass++)
        {
            var before = await State();
            var allowance = (await client.GetAsync("capabilities")).Json["dailyRequests"]!["remaining"]!.GetValue<int>();
            share.Clock.Advance(TimeSpan.FromMinutes(1));
            foreach (var (path, body) in checks.Concat(checks))
            {
                var response = (await client.PostAsync(path, body, null)).Expect(HttpStatusCode.OK);
                Assert.Equal((--allowance).ToString(System.Globalization.CultureInfo.InvariantCulture), response.Header("X-RateLimit-Remaining"));
                var error = Assert.Single(response.Json["errors"]!.AsArray(), e => e!.Str("code") == "hash_conflict")!;
                Assert.Null(error["claim"]);
                Assert.Equal(holder, error["match"]!.Str("videoId"));
                Assert.Equal(version, error["match"]!.Str("versionId"));
            }
            Assert.Equal(before, await State());
            Assert.Equal(1, (await client.GetAsync($"drafts/{draft}")).Json["version"]!.GetValue<int>());
            Assert.Equal(1, (await client.GetAsync($"submissions/{submission}")).Json["revision"]!.GetValue<int>());
            if (pass == 0)
            {
                // The previews that flagged a claim left the contract (decision record 0048). Only a write claims.
                (await client.PostAsync("proposals/preview", proposal, null)).Expect(HttpStatusCode.NotFound, "not_found");
                var refused = (await client.PostAsync("proposals", proposal)).Expect(HttpStatusCode.Conflict, "hash_conflict");
                Assert.NotNull(refused.Json["details"]!["reportId"]);
            }
            else if (pass == 1)
            {
                (await client.PostAsync($"videos/{holder}/versions/{version}/reports", new { explanation = "Wrong cut." })).Expect(HttpStatusCode.OK);
            }
        }
        var subject = (await world.Reader.ReportFieldAsync(holder, "title")).Str("subjectKey");
        await world.Admin.DecideAsync(subject, "hide");
        var withheld = (await client.PostAsync("proposals/validate", proposal, null)).Expect(HttpStatusCode.OK);
        Assert.Null(Assert.Single(withheld.Json["errors"]!.AsArray(), e => e!.Str("code") == "hash_conflict")!["match"]);
        Assert.DoesNotContain(holder, withheld.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "M4-01")]
    public async Task Upgraded_accounts_get_separate_public_ids_stable_across_keys_and_renames()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var script = MigrationPlanner.LoadEmbedded(typeof(MigrationPlanner).Assembly).Single(s => s.Name.EndsWith("_editor_identities.sql", StringComparison.Ordinal));
        await M2Scenario.ExecuteAsync(share.Database, "ALTER TABLE members DROP COLUMN contribution_id; ALTER TABLE setup_state DROP COLUMN share_id;" + script.Sql);
        using var one = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Editor", "contribute")).Secret);
        using var two = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Replacement", "read")).Secret);
        using var other = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Reader", "read")).Secret);
        var first = (await one.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.NotEqual(world.Cleo.Id(), Guid.Parse(first.Str("memberId")));
        await world.Admin.UpdateSettingsAsync(new JsonObject { ["share.name"] = "New Harbor" });
        await M2Scenario.ExecuteAsync(share.Database, "UPDATE members SET username = 'Renamed', username_normalized = 'renamed' WHERE username = 'cleo'");
        var again = (await two.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("New Harbor", again.Str("name"));
        Assert.Equal(first.Str("shareId"), again.Str("shareId"));
        Assert.Equal("Renamed", again["member"]!.Str("username"));
        Assert.Equal(first.Str("memberId"), again.Str("memberId"));
        var reader = (await other.GetAsync("capabilities")).Expect(HttpStatusCode.OK);
        Assert.Equal(first.Str("shareId"), reader.Json.Str("shareId"));
        Assert.DoesNotContain(first.Str("memberId"), reader.Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Case", "MF3-02")]
    public async Task The_retired_comparison_route_returns_not_found_without_consuming_the_allowance()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var member = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Editor", "read")).Secret);
        using var anonymous = new ContributionClient(share.NewApiClient(null));
        var before = await M4ContributionFailureTests.UsedAsync(share);
        foreach (var client in new[] { anonymous, member })
        {
            var response = (await client.PostAsync("records/resolve", new { }, null)).Expect(HttpStatusCode.NotFound, "not_found");
            Assert.Null(response.Header("X-RateLimit-Remaining"));
        }
        Assert.Equal(before, await M4ContributionFailureTests.UsedAsync(share));
    }

    [Fact]
    [Trait("Case", "M4-01")]
    [Trait("Case", "M4-03")]
    public async Task A_full_record_batch_counts_once_and_reads_still_enforce_their_limits()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var client = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Editor", "read")).Secret);
        var id = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Sea" })))["v"];
        (await client.PostAsync("proposals/validate", new { }, null)).Expect(HttpStatusCode.Forbidden, "insufficient_scope");
        (await client.PostAsync("records/batch", new { items = Enumerable.Repeat(id, 51) }, null)).Expect(HttpStatusCode.BadRequest);
        (await client.PostAsync("records/changes", new { items = Array.Empty<object>() }, null)).Expect(HttpStatusCode.BadRequest);
        var before = await M4ContributionFailureTests.UsedAsync(share);
        var results = await ReadAsync(client, "batch", [.. Enumerable.Repeat<object>(id, 50)]);
        Assert.Equal(50, results.Count);
        Assert.All(results, row => Assert.Equal("published", row!.Str("status")));
        Assert.Equal(before + 1, await M4ContributionFailureTests.UsedAsync(share));
        await M4ContributionFailureTests.SetLimitAsync(world.Admin, "reader", before + 1);
        (await client.PostAsync("records/batch", new { items = new[] { id } }, null))
            .Expect(HttpStatusCode.TooManyRequests, "daily_limit_reached");
    }

    [Fact]
    [Trait("Case", "M4-08")]
    public async Task Only_approval_maps_the_corrected_studio_for_later_independent_video_submissions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var client = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Editor", "contribute", "manage_submissions")).Secret);
        var checkpoint = (await client.GetAsync("submissions")).Json.Str("checkpoint");
        async Task<JsonNode> NextAsync(Guid id, string status)
        {
            var page = (await client.GetAsync($"submission-changes?checkpoint={checkpoint}")).Expect(HttpStatusCode.OK).Json;
            checkpoint = page.Str("checkpoint");
            var summary = Assert.Single(page["items"]!.AsArray(), item => item!.Str("submissionId") == id.ToString())!["submission"]!;
            Assert.Equal(status, summary.Str("status"));
            var record = Assert.Single(summary["records"]!.AsArray())!;
            Assert.Equal(("studio-a", "studio", "create"), (record.Str("ref"), record.Str("type"), record.Str("action")));
            if (status != "approved")
            {
                Assert.Null(record["recordId"]);
            }
            return record;
        }

        async Task<Guid> ProposeAsync(string name) =>
            (await client.PostAsync("proposals", ApiItems.Proposal(ApiItems.Create("studio-a", "studio", new { name }))))
                .Expect(HttpStatusCode.Created).SubmissionId();

        var rejected = await ProposeAsync("Dune");
        await world.Admin.RejectAsync(rejected, 1);
        await NextAsync(rejected, "rejected");
        var withdrawn = await ProposeAsync("Bridge");
        (await client.PostAsync($"submissions/{withdrawn}/withdraw", new { revision = 1 })).Expect(HttpStatusCode.OK);
        await NextAsync(withdrawn, "withdrawn");
        var studio = await ProposeAsync("Northwind");
        await world.Admin.RequestChangesAsync(studio, 1, "Use the full name.");
        await NextAsync(studio, "pending");
        var patch = new { revision = 1, items = new[] { ApiItems.Patch("studio-a", new { name = "Northwind Studio" }) } };
        (await client.PostAsync($"submissions/{studio}/revisions", patch)).Expect(HttpStatusCode.OK);
        await NextAsync(studio, "pending");
        var pending = (await client.GetAsync("records?type=studio&q=Northwind")).Expect(HttpStatusCode.OK).Json;
        Assert.Empty(pending["items"]!.AsArray());
        await world.Admin.ApproveAsync(studio, 2);
        var final = await NextAsync(studio, "approved");
        var id = final.Str("recordId");
        Assert.Equal("Northwind Studio", (await ReadAsync(client, "batch", id))[0]!["document"]!.Str("name"));

        foreach (var title in new[] { "First Light", "Winter", "At the lake" })
        {
            var video = ApiItems.Proposal(ApiItems.Create("clip", "video", new { title, studioIds = new[] { id } }));
            var valid = (await client.PostAsync("proposals/validate", video, null)).Expect(HttpStatusCode.OK).Json;
            video["previewToken"] = valid.Str("previewToken");
            var submitted = (await client.PostAsync("proposals", video)).Expect(HttpStatusCode.Created).SubmissionId();
            Assert.Equal("pending", (await client.GetAsync($"submissions/{submitted}")).Json.Str("status"));
            await world.Admin.ApproveAsync(submitted, 1);
            var published = (await client.GetAsync($"submissions/{submitted}")).Json["records"]![0]!.Str("recordId");
            Assert.Equal(id, (await world.Reader.RecordAsync(published))["studioIds"]![0]!.GetValue<string>());
        }
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records WHERE type = 'studio'"));
    }

    [Fact]
    [Trait("Case", "M4-07")]
    public async Task Snapshots_track_live_versions_and_visible_links_and_only_authorized_archives_are_identified()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Western" }),
            M2Scenario.Create("v", "video", new { title = "Summer", studioIds = new[] { "s" } }),
            M2Scenario.Create("old", "tag", new { name = "Tide" }),
            M2Scenario.Create("new", "tag", new { name = "Ocean" }));
        var id = ids["v"];
        using var editor = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Editor", "contribute")).Secret);
        using var reader = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Catalog", "read")).Secret);
        var batch = await ReadAsync(reader, "batch", id, "nosuchrecord0001", id, ids["s"]);
        Assert.True(JsonNode.DeepEquals(batch[0], batch[2]));
        Assert.Empty(batch[0]!["versions"]!.AsArray());
        Assert.Null(batch[3]!["versions"]);
        Assert.Equal("missing", batch[1]!.Str("status"));
        var first = new { id, revision = 1, changeToken = batch[0]!.Str("changeToken") };
        Assert.Equal("unchanged", (await ReadAsync(editor, "changes", first))[0]!.Str("status"));
        var version = await world.Admin.AddVersionAsync(id, HashScenario.Hash(4311));
        var changes = await ReadAsync(editor, "changes", first, new { id, revision = 1 });
        Assert.Equal(["changed", "unchanged"], changes.Select(i => i!.Str("status")));
        batch = await ReadAsync(reader, "batch", id);
        Assert.Equal(version, batch[0]!["versions"]![0]!.Str("id"));
        var afterVersion = new { id, revision = 1, changeToken = batch[0]!.Str("changeToken") };
        await world.Reader.ConfirmAsync(id, version);
        Assert.Equal("changed", (await ReadAsync(editor, "changes", afterVersion))[0]!.Str("status"));
        var afterConfirmation = new { id, revision = 1, changeToken = (await ReadAsync(editor, "batch", id))[0]!.Str("changeToken") };
        await world.Admin.PublishDirectlyAsync(M2Scenario.Edit(ids["s"], "studio", 1, new { name = "Western Pictures" }));
        changes = await ReadAsync(editor, "changes", afterConfirmation, new { id = ids["s"], revision = 1 });
        Assert.Equal(["unchanged", "changed"], changes.Select(i => i!.Str("status")));
        await world.Admin.DecideAsync((await world.Reader.ReportFieldAsync(ids["s"], "name")).Str("subjectKey"), "hide");
        changes = await ReadAsync(editor, "changes", afterConfirmation, new { id = ids["s"], revision = 2 });
        Assert.Equal(["changed", "missing"], changes.Select(i => i!.Str("status")));
        batch = await ReadAsync(editor, "batch", id);
        Assert.DoesNotContain(ids["s"], batch.ToJsonString(), StringComparison.Ordinal);
        await world.Admin.ArchiveAsync(id);
        Assert.Equal("missing", (await ReadAsync(reader, "changes", first))[0]!.Str("status"));
        var archived = (await ReadAsync(editor, "changes", first))[0]!;
        Assert.Equal("archived", archived.Str("status"));
        Assert.Equal(2, archived.AsObject().Count);
        Assert.Equal("missing", (await ReadAsync(editor, "batch", id))[0]!.Str("status"));

        var survivorId = ids["new"];
        var retiredId = ids["old"];
        const string merges = "/api/web/review/merges";
        var preview = await world.Admin.PostAsync<JsonObject>(merges + "/preview", new { survivorId, retiredId });
        await M2Scenario.ReadCreatedAsync<JsonObject>(await world.Admin.SendAsync(HttpMethod.Post, merges, new
        {
            survivorId,
            retiredId,
            reason = "Same tag.",
            previewToken = preview.Str("previewToken"),
        }));
        var known = new { id = retiredId, revision = 1 };
        var merged = (await ReadAsync(editor, "changes", known))[0]!;
        Assert.Equal(("merged", survivorId), (merged.Str("status"), merged.Str("currentId")));
        Assert.Equal(survivorId, (await ReadAsync(editor, "batch", retiredId))[0]!.Str("currentId"));
        reader.Http.DefaultRequestHeaders.Add("Prefer", "include-read-proof");
        var redirected = await ReadAsync(reader, "batch", retiredId, survivorId);
        Assert.Null(redirected[0]!["readProof"]);
        Assert.NotNull(redirected[1]!["readProof"]);
        await world.Admin.DecideAsync((await world.Reader.ReportRecordAsync(survivorId)).Str("subjectKey"), "hide");
        Assert.Equal("missing", (await ReadAsync(editor, "changes", known))[0]!.Str("status"));
        Assert.Equal("missing", (await ReadAsync(editor, "batch", retiredId))[0]!.Str("status"));
    }
}
