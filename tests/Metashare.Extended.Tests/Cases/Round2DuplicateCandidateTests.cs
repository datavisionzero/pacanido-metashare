using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The duplicate check compares at most 500 candidates, ordered by match quality in PostgreSQL, so more than 500
/// similar names never push an exact match out (reconciliation, other findings: candidates cut at 500 without an order).
/// </summary>
public sealed class Round2DuplicateCandidateTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-06")]
    public async Task An_exact_match_is_found_among_more_than_500_similar_published_and_pending_names()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);

        // 600 published people named like "Mara Linden 17", then the exact "Mara Lind", stored after all of them.
        var seed = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Mara Linden" })))["p"];
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO records
            SELECT (jsonb_populate_record(r, jsonb_build_object('id', 'similar' || g,
                'document', jsonb_set(r.document, ARRAY['name'], to_jsonb('Mara Linden ' || g))))).*
            FROM records r, generate_series(1, 600) g WHERE r.id = '{seed}';
            INSERT INTO record_names
            SELECT (jsonb_populate_record(n, jsonb_build_object('record_id', 'similar' || g, 'name', n.name || ' ' || g,
                'name_key', n.name_key || ' ' || g, 'match_key', n.match_key || ' ' || g, 'unique_scope', NULL, 'unique_key', NULL))).*
            FROM record_names n, generate_series(1, 600) g WHERE n.record_id = '{seed}';
            """);
        var exact = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("p", "person", new { name = "Mara Lind" }, explanation: "Another person.")))["p"];

        // 600 pending proposals named like "Ines Morelle 17", then a pending "Ines Moreau".
        var pendingSeed = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("n", "person", new { name = "Ines Morelle" }));
        await M2Scenario.ExecuteAsync(share.Database, $"""
            INSERT INTO submissions
            SELECT (jsonb_populate_record(s, jsonb_build_object('id', ('00000000-0000-4000-8000-' || lpad(g::text, 12, '0'))::uuid))).*
            FROM submissions s, generate_series(1, 600) g WHERE s.id = '{pendingSeed}';
            INSERT INTO submission_names
            SELECT (jsonb_populate_record(n, jsonb_build_object('submission_id', ('00000000-0000-4000-8000-' || lpad(g::text, 12, '0'))::uuid,
                'name', n.name || ' ' || g, 'name_key', n.name_key || ' ' || g, 'match_key', n.match_key || ' ' || g,
                'unique_scope', NULL, 'unique_key', NULL))).*
            FROM submission_names n, generate_series(1, 600) g WHERE n.submission_id = '{pendingSeed}';
            """);
        var dana = await share.AddMemberAsync(world.Admin, "contributor", "dana");
        await dana.SubmitForReviewAsync(M2Scenario.Create("n", "person", new { name = "Ines Moreau" }, explanation: "Another person."));

        using var client = new ContributionClient(share, (await world.Carla.CreateApiKeyAsync("Organizer", "read", "contribute")).Secret);
        JsonArray Matches(JsonObject preview) => Assert.Single(preview["duplicates"]!.AsArray())!["matches"]!.AsArray();

        var published = (await client.PostAsync("proposals/validate", ApiItems.Proposal(ApiItems.Create("n", "person", new { name = "Mara Lind" })), operationKey: null))
            .Expect(HttpStatusCode.OK).Json;
        Assert.Contains(Matches(published), m => m!["recordId"]?.GetValue<string>() == exact && m["strength"]!.GetValue<string>() == "exact");

        var pending = (await client.PostAsync("proposals/validate", ApiItems.Proposal(ApiItems.Create("n", "person", new { name = "Ines Moreau" })), operationKey: null))
            .Expect(HttpStatusCode.OK).Json;
        Assert.Contains(Matches(pending), m => m!["kind"]!.GetValue<string>() == "pending_submission" && m["strength"]!.GetValue<string>() == "exact");
    }
}
