using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Matches through the Contribution API, the parts of M3-06, M3-07, and M3-09 that waited for it: one member's two keys
/// confirming the same match count once, the supplier cannot confirm, a repeated addition is never a confirmation, a
/// report filed through the API is decided in the web app and its outcome is read back through the API, and a reassignment
/// request for a reserved OSHash waits for a reviewer and then moves the hash.
/// </summary>
public sealed class M4ContributionMatchTests(PostgresFixture postgres)
{
    private static readonly string[] Titles = ["Harbor at dawn", "Quarry lights", "Orchard in winter"];

    [Fact]
    [Trait("Case", "M3-06")]
    [Trait("Case", "M3-07")]
    [Trait("Case", "M4-02")]
    public async Task Two_keys_of_one_member_confirm_once_the_supplier_cannot_and_a_repeated_addition_never_confirms()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.SetMinimumConfirmationsAsync(2);
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var lookups = share.NewApiClient((await rhea.CreateApiKeyAsync("Library")).Secret);
        using var supplier = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute")).Secret);
        using var cleoKey = new ContributionClient(share, (await cleo.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute")).Secret);
        using var living = new ContributionClient(share, (await rhea.CreateApiKeyAsync("Living room", "read", "confirm")).Secret);
        using var laptop = new ContributionClient(share, (await rhea.CreateApiKeyAsync("Laptop", "read", "confirm")).Secret);
        var noDetails = new { consent = new { fileSize = false, resolution = false, durationSeconds = false } };

        // Three rounds, each on its own video: the supplier adds a version through the API, then Rhea's two keys
        // confirm it at the same moment. They count as one member, so the match stays probable at threshold two.
        for (var round = 0; round < 3; round++)
        {
            var video = (await admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = Titles[round] })))["v"];
            var hash = HashScenario.Hash(1500 + round);
            var added = (await supplier.PostAsync($"videos/{video}/versions", new { oshash = hash, label = "1080p" })).Expect(HttpStatusCode.Created).Json;
            Assert.Equal("added", added.Str("outcome"));
            var version = added["version"]!.Str("id");
            Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(lookups, hash));
            var association = await HashScenario.LiveAssociationAsync(share, hash);

            (await supplier.PostAsync($"videos/{video}/versions/{version}/confirmations", noDetails)).Expect(HttpStatusCode.Forbidden, "own_match");

            var racing = await Task.WhenAll(
                living.PostAsync($"videos/{video}/versions/{version}/confirmations", noDetails),
                laptop.PostAsync($"videos/{video}/versions/{version}/confirmations", noDetails));
            Assert.Single(racing, r => r.Status == HttpStatusCode.Created && r.Json.Str("outcome") == "confirmed");
            Assert.Single(racing, r => r.Status == HttpStatusCode.OK && r.Json.Str("outcome") == "already_confirmed");
            Assert.Equal(1, await HashScenario.CountedConfirmationsAsync(share, association));
            Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(lookups, hash));

            // Another member adds the same file again: the addition exists and is not a confirmation.
            var repeated = (await cleoKey.PostAsync($"videos/{video}/versions", new { oshash = hash })).Expect(HttpStatusCode.OK).Json;
            Assert.Equal(("exists", "confirm_match"), (repeated.Str("outcome"), repeated.Str("nextStep")));
            Assert.Equal(1, await HashScenario.CountedConfirmationsAsync(share, association));
            Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(lookups, hash));

            // Cleo's explicit confirmation is the second member, and the match becomes exact.
            (await cleoKey.PostAsync($"videos/{video}/versions/{version}/confirmations", noDetails)).Expect(HttpStatusCode.Created);
            Assert.Equal(2, await HashScenario.CountedConfirmationsAsync(share, association));
            Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(lookups, hash));

            if (round > 0)
            {
                continue;
            }

            // A report withdraws only the reporter’s evidence and leaves the match published, and the reporter
            // reads the outcome and the reason back through the API without learning about other reporters.
            var report = (await laptop.PostAsync($"videos/{video}/versions/{version}/reports", new { explanation = "The file is the trailer." }))
                .Expect(HttpStatusCode.Created).Json;
            (await cleoKey.PostAsync($"videos/{video}/versions/{version}/reports", new { explanation = "Cleo thinks it is a different cut." }))
                .Expect(HttpStatusCode.Created);
            Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(lookups, hash));
            var open = (await living.GetAsync($"match-reports/{report.Str("id")}")).Expect(HttpStatusCode.OK).Json;
            Assert.Equal("open", open.Str("status"));
            Assert.DoesNotContain("Cleo", open.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            await mona.DecideAsync(association, new { decision = "dismiss", reason = "The match is the feature." });
            var decided = (await living.GetAsync($"match-reports/{report.Str("id")}")).Expect(HttpStatusCode.OK).Json;
            Assert.Equal(("dismissed", "The match is the feature."), (decided.Str("status"), decided.Str("decisionReason")));
            Assert.Single((await laptop.GetAsync("match-reports")).Expect(HttpStatusCode.OK).Json["items"]!.AsArray());
            Assert.Equal("probable", await HashScenario.LookupConfidenceAsync(lookups, hash));
        }
    }

    [Fact]
    [Trait("Case", "M3-09")]
    [Trait("Case", "M4-08")]
    public async Task A_reassignment_request_through_the_api_waits_for_a_reviewer_and_then_moves_the_reserved_hash()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "trusted_contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        using var lookups = share.NewApiClient((await rhea.CreateApiKeyAsync("Library")).Secret);
        using var client = new ContributionClient(share, (await carla.CreateApiKeyAsync("Organizer", "read", "contribute", "manage_submissions")).Secret);
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("old", "video", new { title = "Harbor at dawn (old upload)" }),
            M2Scenario.Create("new", "video", new { title = "Harbor at dawn" }));
        var hash = HashScenario.Hash(1601);
        await admin.AddVersionAsync(ids["old"], hash);
        await mona.ArchiveAsync(ids["old"], "Duplicate upload.");
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(lookups, hash)).Status);

        // Adding the reserved hash elsewhere is refused with the next step.
        var reserved = (await client.PostAsync($"videos/{ids["new"]}/versions", new { oshash = hash })).Expect(HttpStatusCode.Conflict, "hash_reserved");
        Assert.Contains("request_reassignment", reserved.Text, StringComparison.Ordinal);

        // The request is a proposal item that always waits for a reviewer, also from a Trusted Contributor.
        JsonObject Request() => ApiItems.Proposal(new JsonObject
        {
            ["ref"] = ids["new"],
            ["type"] = "video",
            ["action"] = "reassign",
            ["versions"] = new JsonArray(new JsonObject { ["oshash"] = hash }),
            ["explanation"] = "The archived upload was a duplicate; the file belongs here.",
        });
        var preview = (await client.PostAsync("proposals/validate", Request(), operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.True(preview["valid"]!.GetValue<bool>(), preview.ToJsonString());
        Assert.Equal("manual_decision", preview["review"]!.Str("route"));
        var submitted = (await client.PostAsync("proposals", Request())).Expect(HttpStatusCode.Created).Json;
        Assert.Equal(("submitted", "manual_decision"), (submitted.Str("outcome"), submitted["review"]!.Str("route")));
        var id = Guid.Parse(submitted.Str("submissionId"));
        var listed = (await client.GetAsync("submissions")).Expect(HttpStatusCode.OK).Json;
        var checkpoint = listed.Str("checkpoint");

        // One request per hash can be open; the hash stays reserved until the decision.
        var second = await client.PostAsync("proposals", Request());
        Assert.True(second.Status is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, second.Text);
        Assert.Contains("reassignment_request_open", second.Text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(lookups, hash)).Status);

        // The Moderator approves in the web app; the hash resolves to the requested video and the client reads the outcome.
        await mona.ApproveAsync(id, 1);
        var (status, match) = await SourceApi.LookupAsync(lookups, hash);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(ids["new"], match!["document"]!["video"]!["id"]!.GetValue<string>());
        var changes = (await client.GetAsync($"submission-changes?checkpoint={checkpoint}")).Expect(HttpStatusCode.OK).Json;
        var change = Assert.Single(changes["items"]!.AsArray())!;
        Assert.Equal("approved", change["submission"]!.Str("status"));
        Assert.Contains(change["events"]!.AsArray(), e => e!.Str("kind") == "approved");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ids["old"]));
    }
}
