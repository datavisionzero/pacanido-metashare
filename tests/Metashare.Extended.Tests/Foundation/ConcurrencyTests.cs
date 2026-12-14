using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Cases;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// Competing requests against PostgreSQL: decisions, hash associations, version limits, and record locks must hold
/// under concurrency because the database enforces them, not the order of requests.
/// </summary>
public sealed class ConcurrencyTests(PostgresFixture postgres)
{
    private const int Parallel = 8;

    [Fact]
    public async Task Simultaneous_approvals_publish_exactly_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var reviewers = await ReviewersAsync(share, world);
        var submissionId = (await world.Contributor.PreviewAndSubmitAsync(await world.Contributor.CreateDraftAsync(CatalogScenario.NewVideo("Signal study")))).SubmissionId!.Value;

        var statuses = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(async i =>
        {
            using var response = await reviewers[i % reviewers.Count].SendAsync(HttpMethod.Post,
                $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 });
            return response.StatusCode;
        }));

        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(Parallel - 1, statuses.Count(s => s == HttpStatusCode.Conflict));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions"));
        Assert.Equal("approved", await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT status FROM submissions"));
    }

    [Fact]
    public async Task An_approval_racing_a_rejection_leaves_one_consistent_outcome()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var reviewers = await ReviewersAsync(share, world);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");

        for (var round = 0; round < 3; round++)
        {
            var title = $"Signal study take {round}";
            var revision = round + 1;
            var draft = await world.Contributor.CreateDraftAsync(CatalogScenario.EditVideo(videoId, revision, new JsonObject { ["title"] = title }));
            var submissionId = (await world.Contributor.PreviewAndSubmitAsync(draft)).SubmissionId!.Value;
            var approve = Send(reviewers[0], $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 });
            var reject = Send(reviewers[1], $"/api/web/review/submissions/{submissionId}/reject", new { revision = 1, reason = "Racing decision" });
            var results = await Task.WhenAll(approve, reject);

            Assert.Equal(1, results.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(1, results.Count(s => s == HttpStatusCode.Conflict));
            var status = await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{submissionId}'");
            var detail = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
            Assert.Equal(results[0] == HttpStatusCode.OK ? "approved" : "rejected", status);
            Assert.Null(detail.Lock);
            if (status == "approved")
            {
                Assert.Equal((revision + 1, title), (detail.Revision, detail.Document["title"]!.GetValue<string>()));
            }
            else
            {
                // Keep the revision numbering of later rounds aligned with the published record.
                Assert.Equal(revision, detail.Revision);
                var retry = await world.Contributor.CreateDraftAsync(CatalogScenario.EditVideo(videoId, revision, new JsonObject { ["title"] = title }));
                await world.Admin.ApproveAsync((await world.Contributor.PreviewAndSubmitAsync(retry)).SubmissionId!.Value, 1);
            }
        }
    }

    [Fact]
    public async Task Simultaneous_additions_of_one_hash_leave_exactly_one_association()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var signal = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        var relay = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Relay notes");
        var second = await share.AddMemberAsync(world.Admin, "contributor", "cleo");

        // The same video from two members at once: one addition, the rest see the existing version.
        var same = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(i =>
            (i % 2 == 0 ? world.Contributor : second).AddVersionAsync(signal, new { oshash = PacanidoFixture.KnownOsHash })));
        Assert.Equal(1, same.Count(r => r.Status == HttpStatusCode.Created));
        Assert.Equal(Parallel - 1, same.Count(r => r.Status == HttpStatusCode.OK && r.Result!.Outcome == "exists"));
        Assert.Single(same.Select(r => r.Result!.Version.Id).Distinct());

        // Two videos competing for a new hash: exactly one wins, the other gets a conflict.
        var contested = PacanidoFixture.NewUnknownOsHash();
        var race = await Task.WhenAll(Enumerable.Range(0, Parallel).Select(i =>
            world.Contributor.AddVersionAsync(i % 2 == 0 ? signal : relay, new { oshash = contested })));
        Assert.Equal(1, race.Count(r => r.Status == HttpStatusCode.Created));
        Assert.All(race.Where(r => r.Status != HttpStatusCode.Created), r => Assert.True(
            r.Status == HttpStatusCode.Conflict ? r.Error!.Code == "hash_conflict" : r.Status == HttpStatusCode.OK && r.Result!.Outcome == "exists"));

        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_associations"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM video_versions"));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(DISTINCT hash) FROM hash_associations WHERE state = 'live'"));
    }

    [Fact]
    public async Task The_version_limit_holds_under_concurrent_additions()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Many encodes");
        for (var i = 0; i < 97; i++)
        {
            var (status, _, _) = await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.NewUnknownOsHash() });
            Assert.Equal(HttpStatusCode.Created, status);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.NewUnknownOsHash() })));

        Assert.Equal(3, results.Count(r => r.Status == HttpStatusCode.Created));
        Assert.All(results.Where(r => r.Status != HttpStatusCode.Created), r => Assert.Equal("version_limit_reached", r.Error!.Code));
        Assert.Equal(100L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM video_versions"));
        Assert.Equal(100, (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Versions!.Count);
    }

    [Fact]
    public async Task Competing_submissions_for_one_record_acquire_its_lock_once()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        var members = new List<MemberClient> { world.Contributor };
        for (var i = 0; i < 3; i++)
        {
            members.Add(await share.AddMemberAsync(world.Admin, "contributor", $"rival{i}"));
        }
        var prepared = new List<(MemberClient Member, DraftDto Draft, string Token)>();
        foreach (var member in members)
        {
            var draft = await member.CreateDraftAsync(CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = $"Title by {member.Username}" }));
            prepared.Add((member, draft, (await member.PreviewAsync(draft)).PreviewToken!));
        }

        var results = await Task.WhenAll(prepared.Select(p =>
            Send(p.Member, $"/api/web/contributions/drafts/{p.Draft.Id}/submit", new { version = p.Draft.Version, previewToken = p.Token })));

        Assert.Equal(1, results.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(members.Count - 1, results.Count(s => s == HttpStatusCode.Conflict));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_locks"));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions WHERE status = 'pending'"));
        // The losers keep their drafts.
        Assert.Equal((long)members.Count - 1, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM drafts"));
    }

    /// <summary>
    /// Two independent reviewers: the Administrator and a Moderator. Role management arrives in M2, so the test promotes
    /// an invited member in the database.
    /// </summary>
    private static async Task<List<MemberClient>> ReviewersAsync(TestShare share, M1World world)
    {
        var moderator = await share.AddMemberAsync(world.Admin, "trusted_contributor", "mona");
        await DatabaseSnapshot.ScalarAsync<int>(share.Database, "UPDATE members SET role = 'moderator' WHERE username = 'mona' RETURNING 0");
        var secondSession = share.NewMember();
        await secondSession.SignInAsync(ShareScenario.AdministratorName);
        return [world.Admin, moderator, secondSession];
    }

    private static async Task<HttpStatusCode> Send(MemberClient member, string path, object body)
    {
        using var response = await member.SendAsync(HttpMethod.Post, path, body);
        return response.StatusCode;
    }
}
