using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-05 at the HTTP boundary (the rules themselves are unit tested in <c>HashRulesTests</c>): the 101st standalone
/// version and a proposal that would exceed 100 versions are refused, confirming an existing match stays possible at
/// the limit, a removal in the same proposal makes room, and malformed hashes and too small files are rejected.
/// </summary>
public sealed class M3VersionLimitTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-05")]
    public async Task The_hundred_and_first_version_is_refused_while_confirming_and_replacing_stay_possible()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("a", "video", new { title = "Signal study" })))["a"];

        // Malformed hashes and files below 131,072 bytes are rejected; leading zeros are kept.
        foreach (var malformed in new[] { "5E70000000000001", "5e7000000000001", "5e70000000000000z" })
        {
            var (status, _, error) = await world.Carla.AddVersionAsync(videoId, new { oshash = malformed });
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "invalid_oshash"), (status, error!.Fields!.Single().Code));
        }
        var (smallStatus, _, small) = await world.Carla.AddVersionAsync(videoId, new { oshash = HashScenario.Hash(0), fileSize = 131_071 });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "file_too_small"), (smallStatus, small!.Fields!.Single().Code));

        var versions = new List<string>();
        for (var i = 0; i < 100; i++)
        {
            versions.Add(await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(i), i == 0 ? null : $"Cut {i}"));
        }
        Assert.Equal(HashScenario.Hash(0), (await world.Reader.VisibleVersionsAsync(videoId))!.Single(v => v.Id == versions[0]).Oshash);
        Assert.Equal(100, (await world.Reader.VisibleVersionsAsync(videoId))!.Count);

        // The 101st standalone addition is refused and stores nothing.
        var (limitStatus, _, limit) = await world.Carla.AddVersionAsync(videoId, new { oshash = HashScenario.Hash(100) });
        Assert.Equal((HttpStatusCode.Conflict, "version_limit_reached"), (limitStatus, limit!.Code));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM hash_associations WHERE hash = '{HashScenario.Hash(100)}'"));

        // Repeating a known hash and confirming an existing match still work at the limit.
        var (repeatStatus, repeat, _) = await world.Cleo.AddVersionAsync(videoId, new { oshash = HashScenario.Hash(5) });
        Assert.Equal((HttpStatusCode.OK, versions[5]), (repeatStatus, repeat!.Version.Id));
        Assert.Equal("confirmed", (await world.Cleo.ConfirmAsync(videoId, versions[5]))["outcome"]!.GetValue<string>());

        // A proposal that would exceed the limit is blocked at preview; one that removes a version in the same operation fits.
        object Edit(string[] removed, params string[] added) => new
        {
            @ref = videoId,
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new JsonObject { ["title"] = "Signal study" },
            removedVersions = removed,
            versions = added.Select(h => new { oshash = h }).ToArray(),
        };
        var oversized = await tara.CreateDraftAsync(Edit([], HashScenario.Hash(100), HashScenario.Hash(101)));
        Assert.Contains((await tara.PreviewAsync(oversized)).Errors, e => e.Code == "version_limit_reached");
        await MemberClient.Expect(await tara.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{oversized.Id}"), HttpStatusCode.NoContent);
        var tooFew = await tara.CreateDraftAsync(Edit([versions[1]], HashScenario.Hash(100), HashScenario.Hash(101)));
        Assert.Contains((await tara.PreviewAsync(tooFew)).Errors, e => e.Code == "version_limit_reached");
        await MemberClient.Expect(await tara.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{tooFew.Id}"), HttpStatusCode.NoContent);
        var fits = await tara.CreateDraftAsync(Edit([versions[1]], HashScenario.Hash(100)));
        Assert.Equal("published", (await tara.PreviewAndSubmitAsync(fits)).Outcome);
        var after = (await world.Reader.VisibleVersionsAsync(videoId))!;
        Assert.Equal(100, after.Count);
        Assert.Contains(after, v => v.Oshash == HashScenario.Hash(100));
        Assert.DoesNotContain(after, v => v.Id == versions[1]);
    }
    [Fact]
    [Trait("Case", "M3-05")]
    public async Task A_leading_zero_hash_is_stored_and_found_unchanged_and_the_limit_also_holds_for_reassignments()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Signal study" }),
            M2Scenario.Create("b", "video", new { title = "Relay notes" }),
            M2Scenario.Create("c", "video", new { title = "Beacon" }));

        // A hash with leading zeros is kept exactly as given and looked up the same way; 131,072 bytes is accepted.
        const string Leading = "00000000000000ab";
        var (status, added, _) = await world.Carla.AddVersionAsync(ids["b"], new { oshash = Leading, fileSize = 131_072 });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal((Leading, 131_072L), (added!.Version.Oshash, added.Version.FileSize!.Value));
        Assert.Equal(Leading, (await world.Reader.VisibleVersionsAsync(ids["b"]))!.Single().Oshash);
        var (found, match) = await SourceApi.LookupAsync(api, Leading);
        Assert.Equal((HttpStatusCode.OK, ids["b"]), (found, match!["document"]!["video"]!["id"]!.GetValue<string>()));

        // Video a holds 100 versions.
        for (var i = 0; i < 100; i++)
        {
            await world.Carla.AddVersionAsync(ids["a"], HashScenario.Hash(i));
        }

        // A report decision cannot reassign a match onto the full video, and nothing changes.
        var onC = await world.Carla.AddVersionAsync(ids["c"], HashScenario.Hash(200));
        await world.Carla.AddVersionAsync(ids["c"], HashScenario.Hash(201));
        await world.Cleo.ReportAsync(ids["c"], onC, "This is the other film.", ids["a"]);
        var association = await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(200));
        using (var refused = await world.Admin.TryDecideAsync(association, new { decision = "reassign", reason = "Other film.", expectArchival = false, targetVideoId = ids["a"] }))
        {
            Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("version_limit_reached", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(association, await HashScenario.LiveAssociationAsync(share, HashScenario.Hash(200)));
        Assert.Equal(100, (await world.Reader.VisibleVersionsAsync(ids["a"]))!.Count);

        // A request to move a reserved hash onto the full video is refused as well.
        await world.Admin.ArchiveAsync(ids["b"]);
        using (var request = await world.Cleo.TryRequestReassignmentAsync(Leading, ids["a"]))
        {
            Assert.NotEqual(HttpStatusCode.Created, request.StatusCode);
            Assert.Contains("version_limit_reached", await request.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(ids["b"], await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT video_id FROM hash_associations WHERE hash = '{Leading}' AND state = 'live'"));
    }
}
