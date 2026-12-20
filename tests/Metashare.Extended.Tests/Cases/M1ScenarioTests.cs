using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The whole M1 scenario, M1-01 through M1-06 in order, on one fresh share with separate sessions for the
/// Administrator, the Contributor, and the Reader, a disposable Read key, and the known OSHash of the pinned fixture.
/// All catalog data comes from member actions.
/// </summary>
public sealed class M1ScenarioTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Scenario", "M1")]
    public async Task Three_members_complete_the_first_community_workflow_in_order()
    {
        await using var share = await TestShare.StartAsync(postgres);

        // M1-01: setup on an empty database, then a restart and a replay change nothing.
        var admin = await share.CompleteSetupAsync();
        var bootstrap = await admin.RefreshAsync();
        Assert.Equal(new ShareDto(ShareScenario.ShareName, false, "invitation", "optional", false, false), bootstrap.Share);
        Assert.Equal("administrator", bootstrap.Session!.Member.Role);
        Assert.Equal(0, (await admin.GetAsync<HomeDto>("/api/web/home")).Totals.Videos);
        var configured = await DatabaseSnapshot.TakeAsync(share.Database);
        await share.RestartAsync();
        Assert.Equal("setup_complete", (await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/setup", new
        {
            setupCode = TestShare.DefaultSetupCode,
            shareName = "Replay",
            administrator = new { username = "intruder", password = TestShare.PasswordFor("intruder") },
        }, HttpStatusCode.Conflict)).Code);
        Assert.Equal(configured, await DatabaseSnapshot.TakeAsync(share.Database));
        admin = share.NewMember();
        await admin.SignInAsync(ShareScenario.AdministratorName);

        // M1-02: a Contributor and a Reader join by invitation; the Reader's Read key works for discovery only with the key.
        var contributor = await share.AddMemberAsync(admin, "contributor", "carla");
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        Assert.Equal(("contributor", "reader"), (contributor.Session!.Member.Role, reader.Session!.Member.Role));
        var key = await reader.CreateApiKeyAsync("Disposable library key");
        using var api = share.NewApiClient(key.Secret);
        var discovery = await MemberClient.Read<CapabilitiesDto>(await api.GetAsync("v1/capabilities"));
        Assert.Equal(["hashLookup", "batchLookup", "catalog", "search", "sync", "videoFetch"], discovery.Capabilities);
        Assert.Equal(100, discovery.MaxBatchSize);
        Assert.Equal(["publishedOn"], discovery.Filters!["videos"]);
        using (var anonymous = share.NewApiClient(null))
        using (var response = await anonymous.GetAsync("v1/capabilities"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // M1-03: a private title-only draft, previewed and submitted into one review item, invisible to the Reader.
        var draft = await contributor.CreateDraftAsync(CatalogScenario.NewVideo("Signal study"));
        Assert.Equal("draft_not_found", (await admin.FailAsync(HttpMethod.Get, $"/api/web/contributions/drafts/{draft.Id}", null, HttpStatusCode.NotFound)).Code);
        await M1CatalogWorkflowTests.AssertInvisibleToReaderAsync(reader, api);
        var submitted = await contributor.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        var queue = await admin.GetAsync<QueueDto>("/api/web/review/submissions");
        Assert.Equal(submitted.SubmissionId, Assert.Single(queue.Items).Id);
        await M1CatalogWorkflowTests.AssertInvisibleToReaderAsync(reader, api);

        // M1-04: one approval publishes the video; browse and search agree on its ID with no versions.
        var approval = await admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        var videoId = approval.RecordIds!["new-1"];
        Assert.Equal("stale_decision", (await admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{submitted.SubmissionId}/approve",
            new { revision = 1 }, HttpStatusCode.Conflict)).Code);
        var browsed = Assert.Single((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 50 })).Items);
        var searched = Assert.Single((await SourceApi.SearchAsync(api, new { collection = "videos", limit = 50, query = "Signal" })).Items);
        Assert.Equal(videoId, browsed["video"]!["id"]!.GetValue<string>());
        Assert.Equal(videoId, searched["video"]!["id"]!.GetValue<string>());
        Assert.Empty(browsed["versions"]!.AsArray());
        Assert.Equal("approved", Assert.Single((await contributor.GetAsync<SubmissionListDto>("/api/web/contributions/submissions")).Items).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Status);

        // M1-05: the Contributor adds the known file as the first version; the Reader gets an exact match; a repeat is a no-op.
        var (addedStatus, added, _) = await contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal(HttpStatusCode.Created, addedStatus);
        var (lookupStatus, match) = await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash);
        Assert.Equal(HttpStatusCode.OK, lookupStatus);
        Assert.Equal(("exact", videoId), (match!["confidence"]!.GetValue<string>(), match["document"]!["video"]!["id"]!.GetValue<string>()));
        Assert.Single(match["document"]!["versions"]!.AsArray());
        var (repeatStatus, repeat, _) = await contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal((HttpStatusCode.OK, "exists", added!.Version.Id, 0), (repeatStatus, repeat!.Outcome, repeat.Version.Id, repeat.Version.Confirmations));
        var browsedAgain = Assert.Single((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 50 })).Items);
        Assert.Equal(added.Version.Id, Assert.Single(browsedAgain["versions"]!.AsArray())!["id"]!.GetValue<string>());

        // M1-06: a batch with the known file twice and an unknown file, a 404 for the miss, no writes, and revocation.
        var unknown = PacanidoFixture.NewUnknownOsHash();
        var batch = await SourceApi.LookupBatchAsync(api, (7, PacanidoFixture.KnownOsHash), (42, unknown), (99, PacanidoFixture.KnownOsHash));
        Assert.Equal([(7, "match"), (42, "missing"), (99, "match")], batch.Results.OrderBy(r => r.Id).Select(r => (r.Id, r.Status)));
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, unknown)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SourceApi.PostRawAsync(api, $"web/records/{videoId}/versions",
            $"{{\"oshash\":\"{PacanidoFixture.NewUnknownOsHash()}\"}}")).Status);
        using (var revoke = await reader.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{key.Key.Id}"))
        {
            await MemberClient.Expect(revoke, HttpStatusCode.NoContent);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Status);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_associations"));
    }
}
