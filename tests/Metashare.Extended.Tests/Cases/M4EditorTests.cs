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
    [Trait("Case", "M4-01")]
    public async Task Only_visible_consistent_identifiers_resolve_and_names_rank_by_visible_evidence()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "person", new { name = "Mira", alternativeNames = new[] { "River" }, birthDate = "1991-04-04", externalId1 = "00Ab" }),
            M2Scenario.Create("b", "person", new { name = "Ellis" }),
            M2Scenario.Create("s", "studio", new { name = "Western" }),
            M2Scenario.Create("v", "video", new { title = "Summer", alternativeTitles = new[] { "Été" }, studioIds = new[] { "s" }, publishedOn = "2024-03-02" }));
        using var client = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Editor", "read")).Secret);
        var externalId = new { system = "imdb", value = "00Ab" };
        var hits = await ReadAsync(client, "resolve",
            new { type = "person", externalId },
            new { type = "person", names = new[] { "river", "Another" }, birthDate = "1991-04-04" },
            new { type = "video", names = new[] { "ete" }, studioId = ids["s"], publishedOn = "2024-03-02" },
            new { type = "person", id = ids["b"], externalId },
            new { type = "person", externalId = new { system = "imdb", value = "00ab" } },
            new { type = "person", externalId = new { system = "wikidata", value = "00Ab" } },
            new { type = "person", externalId = new { system = "imdb", value = "Ab" } },
            new { type = "studio", id = ids["s"] }, new { type = "studio", names = new[] { "Western" } });
        Assert.Equal(["matched", "candidates", "candidates", "candidates", "missing", "missing", "missing", "matched", "candidates"],
            hits.Select(i => i!.Str("status")));
        Assert.Equal(ids["a"], hits[0]!["candidates"]![0]!.Str("id"));
        Assert.Equal(["alternative_name", "birth_date"], hits[1]!["candidates"]![0]!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal(["alternative_name", "studio", "published_on"], hits[2]!["candidates"]![0]!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Equal(2, hits[3]!["candidates"]!.AsArray().Count);

        foreach (var field in new[] { "externalId1", "alternativeNames", "birthDate" })
        {
            await world.Admin.DecideAsync((await world.Reader.ReportFieldAsync(ids["a"], field)).Str("subjectKey"), "hide");
        }
        hits = await ReadAsync(client, "resolve", new { type = "person", externalId }, new { type = "person", names = new[] { "River" } },
            new { type = "person", names = new[] { "Mira" }, birthDate = "1991-04-04" });
        Assert.Equal(["missing", "missing", "candidates"], hits.Select(i => i!.Str("status")));
        Assert.DoesNotContain("birth_date", hits.ToJsonString(), StringComparison.Ordinal);
        (await client.PostAsync("proposals/validate", new { }, null)).Expect(HttpStatusCode.Forbidden, "insufficient_scope");
        (await client.PostAsync("records/resolve", new { items = new[] { new { type = "video", oshash = "invalid" } } }, null)).Expect(HttpStatusCode.BadRequest);
        (await client.PostAsync("records/batch", new { items = Enumerable.Repeat(ids["v"], 51) }, null)).Expect(HttpStatusCode.BadRequest);
        (await client.PostAsync("records/changes", new { items = Array.Empty<object>() }, null)).Expect(HttpStatusCode.BadRequest);
    }
    [Fact]
    [Trait("Case", "M4-03")]
    public async Task A_full_batch_counts_once_and_visible_evidence_ranks_before_the_candidate_cutoff()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        using var client = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Editor", "read")).Secret);
        // A common title shared by more records than a single resolution may return.
        await M2Scenario.ExecuteAsync(share.Database, """
            WITH seeded AS (
                INSERT INTO records (id, type, state, revision, document, sort_key, created_at, updated_at)
                SELECT 'exvideo' || lpad(i::text, 9, '0'), 'video', 'published', 1,
                    jsonb_build_object('title', 'Sea', 'publishedOn', CASE WHEN i = 12 THEN '2020-05-01' ELSE '2019-04-04' END),
                    'sea', now(), now() FROM generate_series(1,12) AS i RETURNING id
            )
            INSERT INTO record_names (record_id, position, record_type, name, name_key, match_key)
            SELECT id, 0, 'video', 'Sea', 'sea', 'sea' FROM seeded
            """);
        var before = await M4ContributionFailureTests.UsedAsync(share);
        var request = new { type = "video", names = new[] { "Sea" }, publishedOn = "2020-05-01" };
        var results = await ReadAsync(client, "resolve", [.. Enumerable.Repeat<object>(request, 50)]);
        Assert.Equal(50, results.Count);
        Assert.All(results, row =>
        {
            Assert.True(row!["truncated"]!.GetValue<bool>());
            Assert.Equal(10, row["candidates"]!.AsArray().Count);
            Assert.Equal("exvideo000000012", row["candidates"]![0]!.Str("id"));
        });
        Assert.Equal(before + 1, await M4ContributionFailureTests.UsedAsync(share));
        await M4ContributionFailureTests.SetLimitAsync(world.Admin, "reader", before + 1);
        (await client.PostAsync("records/batch", new { items = new[] { "exvideo000000012" } }, null))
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
        Assert.Equal("missing", (await ReadAsync(client, "resolve", new { type = "studio", names = new[] { "Northwind Studio" } }))[0]!.Str("status"));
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
        Assert.Equal("missing", (await ReadAsync(editor, "resolve", new { id = retiredId, type = "tag" }))[0]!.Str("status"));
    }
}
