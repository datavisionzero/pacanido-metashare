using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// MF1-01, the one visibility rule of decision record 0049: a hash that Remote Lookup hides is in none of the reading
/// paths, and a hash that it reveals is in all of them. One video stands for each hidden state: a blocked hash, an
/// archived video, a hidden record, a hidden primary title, and a removed version.
/// </summary>
public sealed class MF1VisibilityTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "MF1-01")]
    [Trait("Case", "MF2-07")]
    public async Task A_hidden_hash_is_in_neither_the_lookup_the_shared_query_the_record_reads_nor_the_index()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.SetMinimumConfirmationsAsync(1);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        using var records = new ContributionClient(share, (await world.Reader.CreateApiKeyAsync("Organizer", "read")).Secret);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("open", "video", new { title = "Open harbor" }),
            M2Scenario.Create("blocked", "video", new { title = "Twin harbor" }),
            M2Scenario.Create("archived", "video", new { title = "Old harbor" }),
            M2Scenario.Create("hidden", "video", new { title = "Spam harbor" }),
            M2Scenario.Create("untitled", "video", new { title = "Quillwort harbor" }),
            M2Scenario.Create("removed", "video", new { title = "Trailer harbor" }));
        string[] all = [.. ids.Values];
        var hash = Enumerable.Range(0, 9).Select(HashScenario.Hash).ToArray();
        var version = new Dictionary<int, string>
        {
            [1] = await world.Carla.AddVersionAsync(ids["open"], hash[1]),
            [2] = await world.Admin.AddVersionAsync(ids["blocked"], hash[2]),
            [3] = await world.Admin.AddVersionAsync(ids["blocked"], hash[3]),
            [4] = await world.Admin.AddVersionAsync(ids["archived"], hash[4]),
            [5] = await world.Admin.AddVersionAsync(ids["hidden"], hash[5]),
            [6] = await world.Admin.AddVersionAsync(ids["untitled"], hash[6]),
            [7] = await world.Admin.AddVersionAsync(ids["removed"], hash[7]),
            [8] = await world.Admin.AddVersionAsync(ids["removed"], hash[8]),
        };
        string[] everyHash = hash[1..];
        await AssertVisibleAsync(everyHash);

        // One video per hidden state.
        await world.Cleo.ReportAsync(ids["blocked"], version[2], "Two films share this file hash.");
        await world.Admin.DecideAsync(await HashScenario.LiveAssociationAsync(share, hash[2]),
            new { decision = "block", reason = "Known collision of two films.", expectArchival = false });
        await mona.ArchiveAsync(ids["archived"]);
        var hiddenRecord = await mona.DecideAsync((await world.Reader.ReportRecordAsync(ids["hidden"])).Str("subjectKey"), "hide", "The record is spam.");
        var hiddenTitle = await mona.DecideAsync((await world.Reader.ReportFieldAsync(ids["untitled"], "title")).Str("subjectKey"), "hide", "The title is a slur.");
        await mona.RemoveVersionDirectlyAsync(ids["removed"], version[7], expectArchival: false);
        await AssertVisibleAsync([hash[1], hash[3], hash[8]]);
        Assert.Equal(new[] { ids["open"], ids["blocked"], ids["removed"] }.Order(StringComparer.Ordinal), (await HashIndexScenario.CurrentAsync(share)).Keys);

        // Lifting a restriction and reactivating the video bring their hashes back. A removed or blocked hash stays out.
        await mona.ReverseAsync(hiddenRecord);
        await mona.ReverseAsync(hiddenTitle);
        await mona.ReactivateAsync(ids["archived"]);
        await AssertVisibleAsync([hash[1], hash[3], hash[4], hash[5], hash[6], hash[8]]);

        async Task AssertVisibleAsync(string[] expected)
        {
            expected = [.. expected.Order(StringComparer.Ordinal)];
            // Remote Lookup, one hash at a time and as a batch.
            var (snapshot, _, _) = await IndexApi.ReadAsync(api, limit: 2);
            var indexed = snapshot.SelectMany(item => item.Value!.Select(v =>
                (Video: item.Key, v.Hashes.Oshash, v.Confidence))).ToList();
            Assert.Equal(expected, indexed.Select(v => v.Oshash).Order(StringComparer.Ordinal));
            var resolved = new List<string>();
            foreach (var value in everyHash)
            {
                var (status, match) = await SourceApi.LookupAsync(api, value);
                if (match is not null)
                {
                    var hit = Assert.Single(indexed, v => v.Oshash == value);
                    Assert.Equal((hit.Video, hit.Confidence), (match["document"]!["video"]!.Str("id"), match.Str("confidence")));
                    resolved.Add(value);
                }
                else
                {
                    Assert.Equal(HttpStatusCode.NotFound, status);
                    Assert.DoesNotContain(indexed, v => v.Oshash == value);
                }
            }
            Assert.Equal(expected, resolved.Order(StringComparer.Ordinal));
            var batch = await SourceApi.LookupBatchAsync(api, [.. everyHash.Select((value, index) => (index, value))]);
            Assert.Equal(expected, batch.Results.Where(r => r.Match is not null).Select(r => everyHash[r.Id]).Order(StringComparer.Ordinal));

            // The shared query, by hash and by video.
            Assert.Equal(expected, await HashIndexScenario.VisibleHashesAsync(share, everyHash));
            var items = await HashIndexScenario.VisibleItemsAsync(share, all);
            Assert.Equal(expected, HashesOf(items.Values));

            // The index journal holds the same items, and no route reads anything else.
            await HashIndexScenario.AssertCurrentAsync(share);
            var index = await HashIndexScenario.CurrentAsync(share);
            Assert.Equal(items, index);

            // The record reads of the Contribution API answer the same versions for a member who may see the video.
            var read = (await records.PostAsync("records/batch", new { items = all }, null)).Expect(HttpStatusCode.OK).Json["items"]!.AsArray();
            var readHashes = read.SelectMany(r => r!["versions"]?.AsArray().Select(v => v!.Str("oshash")) ?? []).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expected, readHashes);
        }
    }

    private static string[] HashesOf(IEnumerable<string> items) =>
        [.. items.SelectMany(i => i.Split(',')).Select(v => v.Split('=')[1].Split(':')[0]).Order(StringComparer.Ordinal)];
}
