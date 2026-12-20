using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// MF1-08 and MF1-10, a share of your own (decision record 0049): one account completes setup, creates one key, and
/// that key alone publishes a video with a file, identifies it, adds a second file and reads the record back. No second
/// member, invitation, mail server or object storage takes part. A direct publication is no submission: it leaves no
/// entry in the submission list or the status feed, so the returned record IDs are the client's only copy.
/// </summary>
public sealed class MF1OwnShareTests(PostgresFixture postgres)
{
    private static string[] Strings(JsonNode? node) => [.. node!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    [Trait("Case", "MF1-08")]
    [Trait("Case", "MF1-10")]
    public async Task One_account_with_one_key_publishes_identifies_and_reads_back_without_a_second_member()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var owner = await share.CompleteSetupAsync();
        var key = (await owner.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions", "confirm")).Secret;

        // From here on only the key acts.
        using var source = share.NewApiClient(key);
        using var client = new ContributionClient(share, key);

        // The same owner key can discover both APIs and synchronize the empty share.
        var discovery = (await source.GetFromJsonAsync<JsonObject>("v1/capabilities", TestContext.Current.CancellationToken))!;
        Assert.Equal(["hashLookup", "batchLookup", "catalog", "search", "sync", "videoFetch"], Strings(discovery["capabilities"]));
        Assert.Equal(["hashIndex"], Strings(discovery["syncCollections"]));
        var start = await IndexApi.ReadAsync(source);
        Assert.Empty(start.Items);
        var capabilities = (await client.GetAsync("capabilities")).Expect(HttpStatusCode.OK).Json;
        Assert.Equal("administrator", capabilities["member"]!.Str("role"));
        Assert.Equal(["read", "confirm", "contribute", "manage_submissions"], Strings(capabilities["rights"]!["effectivePermissions"]));
        Assert.True(capabilities["review"]!["directPublication"]!.GetValue<bool>());

        // Validate and publish a new video with one file. The answer carries the permanent ID and no submission.
        var (first, second, unknown) = (HashScenario.Hash(901), HashScenario.Hash(902), HashScenario.Hash(903));
        var proposal = ApiItems.Proposal(ApiItems.Create("new-video", "video", new { title = "Harbor Lights", publishedOn = "2026-03-14" }, new { oshash = first, label = "1080p" }));
        var preview = (await client.PostAsync("proposals/validate", proposal, operationKey: null)).Expect(HttpStatusCode.OK).Json;
        Assert.True(preview["valid"]!.GetValue<bool>(), preview.ToJsonString());
        Assert.Equal("publish_now", preview.Str("outcome"));
        var operation = ContributionClient.NewOperationKey();
        var published = (await client.PostAsync("proposals", proposal, operation)).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("published", published.Str("outcome"));
        Assert.Null(published["submissionId"]);
        var video = published["recordIds"]!.Str("new-video");

        // A direct publication is no submission: nothing in the tables, the list or the feed, also after a retry.
        var retried = (await client.PostAsync("proposals", proposal, operation)).Json;
        Assert.Equal(video, retried["recordIds"]!.Str("new-video"));
        Assert.Equal((0L, 0L), (
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"),
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submission_events")));
        var listed = (await client.GetAsync("submissions")).Expect(HttpStatusCode.OK).Json;
        Assert.Empty(listed["items"]!.AsArray());
        var feed = (await client.GetAsync($"submission-changes?checkpoint={listed.Str("checkpoint")}")).Expect(HttpStatusCode.OK).Json;
        Assert.Empty(feed["items"]!.AsArray());

        // The file is identified at once, alone and in a batch, as an exact match.
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(source, first));
        var batch = await SourceApi.LookupBatchAsync(source, (1, first), (2, unknown));
        Assert.Equal("exact", batch.Results.Single(r => r.Id == 1).Match!["confidence"]!.GetValue<string>());
        Assert.Null(batch.Results.Single(r => r.Id == 2).Match);

        // A second file of the same video.
        var added = (await client.PostAsync($"videos/{video}/versions", new { oshash = second, label = "4K" })).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("added", added.Str("outcome"));
        var secondVersion = added["version"]!.Str("id");
        Assert.Equal("exact", await HashScenario.LookupConfidenceAsync(source, second));

        // The batch read returns the video with both files, which is how the server reads a matched video.
        var read = (await client.PostAsync("records/batch", new { items = new[] { video } }, null)).Expect(HttpStatusCode.OK).Json["items"]![0]!;
        Assert.Equal(("published", "Harbor Lights"), (read.Str("status"), read["document"]!.Str("title")));
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), read["versions"]!.AsArray().Select(v => v!.Str("oshash")).Order(StringComparer.Ordinal));
        Assert.All(read["versions"]!.AsArray(), v => Assert.Equal("exact", v!.Str("confidence")));

        // The server's automatic observation of the owner's own file counts nothing and changes nothing.
        var observation = (await client.PostAsync("match-observations", new { items = new[] { new { videoId = video, versionId = secondVersion, oshash = second } } }))
            .Expect(HttpStatusCode.OK).Json["items"]!.AsArray().Single()!;
        Assert.Equal("own_match", observation.Str("status"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_confirmations"));

        // Nobody else took part, and the index holds the video with both files.
        Assert.Equal((1L, 0L), (
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM members"),
            await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM invitations")));
        await HashIndexScenario.AssertCurrentAsync(share);
        var item = Assert.Single(await HashIndexScenario.CurrentAsync(share));
        Assert.Equal(video, item.Key);
        Assert.Equal(2, item.Value.Split(',').Length);
        Assert.DoesNotContain("probable", item.Value);
        var delta = await IndexApi.ReadAsync(source, start.Checkpoint);
        Assert.Equal([video], delta.Items.Keys);
        Assert.Equal(2, delta.Items[video]!.Length);
        Assert.All(delta.Items[video]!, version => Assert.Equal("exact", version.Confidence));
        Assert.Equal(2, (await IndexApi.FetchAsync(source, video))["versions"]!.AsArray().Count);
    }
}
