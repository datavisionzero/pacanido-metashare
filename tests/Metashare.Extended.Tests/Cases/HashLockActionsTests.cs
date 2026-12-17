using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// OSHash contributions during a metadata lock (vision: OSHash contributions during a metadata lock). While an open
/// submission locks a published video, members can still confirm its matches, supply missing technical details with
/// consent, and report incorrect matches, in the web app and through the Contribution API. None of these actions changes
/// the pending submission or its locks, and the later approval keeps every detail and report.
/// </summary>
public sealed class HashLockActionsTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M3-07")]
    [Trait("Case", "M4-02")]
    public async Task Confirming_with_details_and_reporting_work_on_a_locked_video_in_both_entry_points_and_leave_the_submission_alone()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var rhea = await share.AddMemberAsync(world.Admin, "reader", "rosa");
        using var rheaKey = new ContributionClient(share, (await rhea.CreateApiKeyAsync("Organizer", "read", "confirm")).Secret);
        using var cleoKey = new ContributionClient(share, (await world.Cleo.CreateApiKeyAsync("Organizer", "read", "confirm", "contribute")).Secret);
        using var lookups = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);

        var videoId = await CatalogScenario.PublishVideoAsync(world.Carla, world.Admin, "Signal study");
        var hash = HashScenario.Hash(4100);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash);
        var association = await HashScenario.LiveAssociationAsync(share, hash);

        // Cleo's open edit locks the video.
        var pending = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(videoId, "video", 1, new { title = "Signal study (1962)" }));
        Assert.Equal([videoId], await M2Scenario.LockedRecordsAsync(share, pending));
        var submissionBefore = await SubmissionRowAsync(share, pending);
        var locksBefore = await LockRowsAsync(share);
        var revisionBefore = (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Revision;

        // The web app: a Reader confirms with consent to share the file size, then reports the match.
        var confirmed = await world.Reader.ConfirmAsync(videoId, versionId, new { shareTechnicalDetails = true, fileSize = 734_003_200L });
        Assert.Equal("confirmed", confirmed["outcome"]!.GetValue<string>());
        Assert.Equal(["fileSize"], confirmed["filledFields"]!.AsArray().Select(f => f!.GetValue<string>()));
        var webReport = await world.Reader.ReportAsync(videoId, versionId, "The opening credits belong to a different film.");

        // The Contribution API: Rhea confirms with consent to share resolution and duration, and reports the match.
        // Cleo, whose own submission holds the lock, can still report it too.
        var apiConfirmed = (await rheaKey.PostAsync($"videos/{videoId}/versions/{versionId}/confirmations", new
        {
            consent = new { fileSize = false, resolution = true, durationSeconds = true },
            width = 1920,
            height = 1080,
            durationSeconds = 5_400,
        })).Expect(HttpStatusCode.Created).Json;
        Assert.Equal(["resolution", "durationSeconds"], apiConfirmed["filledFields"]!.AsArray().Select(f => f!.GetValue<string>()));
        (await rheaKey.PostAsync($"videos/{videoId}/versions/{versionId}/reports", new { explanation = "The runtime does not match the film." }))
            .Expect(HttpStatusCode.Created);
        (await cleoKey.PostAsync($"videos/{videoId}/versions/{versionId}/reports", new { explanation = "I think this is the trailer." }))
            .Expect(HttpStatusCode.Created);

        // Adding a file version through the Contribution API works during the lock too: it goes live at once and leaves
        // the submission and its lock alone (vision: "During a lock, a new valid OSHash goes live").
        var addedHash = HashScenario.Hash(4101);
        var added = (await cleoKey.PostAsync($"videos/{videoId}/versions", new { oshash = addedHash, label = "2160p" })).Expect(HttpStatusCode.Created).Json;
        Assert.Equal("added", added["outcome"]!.GetValue<string>());
        var addedId = added["version"]!["id"]!.GetValue<string>();
        Assert.True(await HashScenario.ResolvesAsync(lookups, addedHash));

        var observation = new { videoId, versionId = addedId, oshash = addedHash };
        Assert.Equal("counted", (await rheaKey.PostAsync("match-observations", new { items = new[] { observation } }))
            .Expect(HttpStatusCode.OK).Json["items"]![0]!.Str("status"));

        // The pending submission, its locks, and the video's revision are untouched; the match stays available.
        Assert.Equal(submissionBefore, await SubmissionRowAsync(share, pending));
        Assert.Equal(locksBefore, await LockRowsAsync(share));
        var during = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal(revisionBefore, during.Revision);
        Assert.Equal("Signal study", during.Document["title"]!.GetValue<string>());
        Assert.Equal(new[] { versionId, addedId }.Order(StringComparer.Ordinal), during.Versions!.Select(v => v.Id).Order(StringComparer.Ordinal));
        var version = Assert.Single(during.Versions!, v => v.Id == versionId);
        Assert.Equal((734_003_200L, 1920, 1080, 5_400d, 0), (version.FileSize, version.Width, version.Height, version.DurationSeconds, version.Confirmations));
        Assert.True(await HashScenario.ResolvesAsync(lookups, hash));
        Assert.Equal(3L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM hash_reports WHERE association_id = {association} AND status = 'open'"));

        // The approval publishes the edit on top of the details and reports without restoring withdrawn evidence.
        await world.Admin.ApproveAsync(pending, 1);
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        var after = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal("Signal study (1962)", after.Document["title"]!.GetValue<string>());
        Assert.Equal(2, after.Versions!.Count);
        Assert.Equal(1, Assert.Single(after.Versions, v => v.Id == addedId).Confirmations);
        version = Assert.Single(after.Versions!, v => v.Id == versionId);
        Assert.Equal((versionId, 734_003_200L, 1920, 1080, 5_400d, 0), (version.Id, version.FileSize, version.Width, version.Height, version.DurationSeconds, version.Confirmations));
        Assert.Equal("open", await HashScenario.ReportStatusAsync(share, webReport));
        Assert.Equal(3, (await world.Admin.ReportedMatchAsync(association))["openReports"]!.GetValue<int>());
    }

    private static async Task<string> SubmissionRowAsync(TestShare share, Guid submissionId) =>
        (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT row_to_json(s)::text FROM submissions s WHERE id = '{submissionId}'"))!;

    private static async Task<string> LockRowsAsync(TestShare share) =>
        await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            "SELECT coalesce(string_agg(record_id || ':' || submission_id || ':' || acquired_at, ',' ORDER BY record_id), '') FROM record_locks") ?? "";
}
