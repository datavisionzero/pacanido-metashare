using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-08 for corrections of published file versions (decision record 0016, "Version corrections") through the draft,
/// preview, submission, review, report, and history endpoints: a correction follows the catalog review policy, locks
/// the video, shows the published and proposed values to reviewers, changes only the version's label and technical
/// details (never the hash, its supplier, or its confirmations), reaches the Metadata Source API, appears in the
/// revision's history, and survives the restoration of an earlier revision. Two corrections of the same version, a
/// correction racing a report decision that removes the version, a correction of a version removed by another edit,
/// and a correction of a field a confirmation filled meanwhile all end in a conflict the author resolves; nothing is
/// overwritten silently.
/// </summary>
public sealed class M3VersionCorrectionTests(PostgresFixture postgres)
{
    private static object Correction(string videoId, int baseRevision, string title, params object[] corrections) =>
        new
        {
            @ref = videoId,
            type = "video",
            action = "edit",
            baseRevision,
            document = new JsonObject { ["title"] = title },
            versionCorrections = corrections,
        };

    private static Task<JsonObject> PreviewAsync(MemberClient member, DraftDto draft) =>
        member.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });

    private static Task<HttpResponseMessage> TrySubmitAsync(MemberClient member, DraftDto draft, string token) =>
        member.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit", new { version = draft.Version, previewToken = token });

    private static string[] Codes(JsonObject preview) => [.. preview["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>())];

    private static async Task<VersionDto> VersionAsync(MemberClient member, string videoId, string versionId) =>
        (await member.VisibleVersionsAsync(videoId))!.Single(v => v.Id == versionId);

    private static JsonObject Entry(JsonObject history, int revision) =>
        history["entries"]!.AsArray().Single(e => e!["revision"]!.GetValue<int>() == revision)!.AsObject();

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task A_correction_follows_the_review_policy_and_changes_only_the_version_details()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Check")).Secret);
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Night ferry" })))["v"];
        var hash = HashScenario.Hash(300);
        var versionId = await world.Carla.AddVersionAsync(videoId, hash, "Theatrical cut");
        var otherId = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(301));
        await world.Reader.ConfirmAsync(videoId, versionId);
        var association = await HashScenario.LiveAssociationAsync(share, hash);

        // Values follow the rules of new versions; every problem is named with its path.
        var invalid = await world.Cleo.CreateDraftAsync(Correction(videoId, 1, "Night ferry",
            new { versionId, label = new string('x', 101), fileSize = 131_071, width = -1, height = 1080 }, new { versionId = "missing", label = "x" }));
        var invalidPreview = await PreviewAsync(world.Cleo, invalid);
        var fields = invalidPreview["errors"]!.AsArray().Select(e => (e!["code"]!.GetValue<string>(), e["field"]!.GetValue<string>())).ToList();
        Assert.Contains(("length", "versionCorrections[0].label"), fields);
        Assert.Contains(("file_too_small", "versionCorrections[0].fileSize"), fields);
        Assert.Contains(("out_of_range", "versionCorrections[0].width"), fields);
        Assert.Contains(("version_not_found", "versionCorrections[1].versionId"), fields);
        Assert.Null(invalidPreview["previewToken"]);
        using (var deleted = await world.Cleo.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{invalid.Id}"))
        {
            await MemberClient.Expect(deleted, HttpStatusCode.NoContent);
        }

        // A Contributor's correction: the draft keeps the values it started from, and the preview shows both sides.
        var draft = await world.Cleo.CreateDraftAsync(Correction(videoId, 1, "Night ferry (1962)",
            new { versionId, label = "Director's cut", fileSize = 734_003_200, width = 1920, height = 1080, durationSeconds = 5400.5 }));
        var stored = (await world.Cleo.GetAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}"))["items"]![0]!["versionCorrections"]![0]!;
        Assert.Equal("Theatrical cut", stored["previous"]!["label"]!.GetValue<string>());
        Assert.True(stored["previous"]!.AsObject().ContainsKey("fileSize"));
        var preview = await PreviewAsync(world.Cleo, draft);
        Assert.Empty(preview["errors"]!.AsArray());
        Assert.Equal("submit_for_review", preview["outcome"]!.GetValue<string>());
        var view = Assert.Single(preview["records"]![0]!["versions"]!.AsArray())!;
        Assert.Equal(("correct", versionId, hash), (view["status"]!.GetValue<string>(), view["versionId"]!.GetValue<string>(), view["oshash"]!.GetValue<string>()));
        Assert.Equal(("Director's cut", "Theatrical cut"), (view["label"]!.GetValue<string>(), view["published"]!["label"]!.GetValue<string>()));
        Assert.Null(view["published"]!["fileSize"]);
        Assert.Equal(["label", "fileSize", "resolution", "durationSeconds"], view["changedFields"]!.AsArray().Select(f => f!.GetValue<string>()));
        var submitted = await world.Cleo.PreviewAndSubmitAsync(draft);
        Assert.Equal("submitted", submitted.Outcome);
        var submissionId = submitted.SubmissionId!.Value;
        Assert.Equal("Theatrical cut", (await VersionAsync(world.Reader, videoId, versionId)).Label);

        // A correction is a metadata change: it locks the video against other edits, while a new version and a
        // confirmation still take effect at once.
        Assert.Contains(videoId, await M2Scenario.LockedRecordsAsync(share, submissionId));
        Assert.Contains("record_locked", Codes(await PreviewAsync(world.Carla, await world.Carla.CreateDraftAsync(M2Scenario.Edit(videoId, "video", 1, new { title = "Night ferry!" })))));
        await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(302));
        await world.Admin.ConfirmAsync(videoId, otherId);

        // The reviewer compares the published and the proposed value of the version.
        var reviewed = (await world.Admin.ReviewAsync(submissionId))["comparison"]![0]!["versions"]![0]!;
        Assert.Equal(("Theatrical cut", "Director's cut"), (reviewed["published"]!["label"]!.GetValue<string>(), reviewed["label"]!.GetValue<string>()));

        // Approval changes the details of the version and nothing about its match.
        await world.Admin.ApproveAsync(submissionId, 1);
        var corrected = await VersionAsync(world.Reader, videoId, versionId);
        Assert.Equal(("Director's cut", 734_003_200L, 1920, 1080, 5400.5, hash, 1),
            (corrected.Label, corrected.FileSize!.Value, corrected.Width!.Value, corrected.Height!.Value, corrected.DurationSeconds!.Value, corrected.Oshash, corrected.Confirmations));
        Assert.Equal($"live|{world.Carla.Id()}|contributor", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT state || '|' || supplied_by || '|' || supplier_role FROM hash_associations WHERE id = {association}"));
        Assert.Equal(1L, await HashScenario.CountedConfirmationsAsync(share, association));
        var (status, match) = await SourceApi.LookupAsync(api, hash);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Director's cut", match!["document"]!["versions"]![0]!["versionLabel"]!.GetValue<string>());
        Assert.Contains((await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 10 })).Items.Single(i => i["video"]!["id"]!.GetValue<string>() == videoId)["versions"]!.AsArray(),
            v => v!["versionLabel"]?.GetValue<string>() == "Director's cut");

        // The revision shows the correction to reviewers; other members see who changed the record and when.
        var history = await world.Admin.GetAsync<JsonObject>($"/api/web/records/{videoId}/history");
        var change = Entry(history, 2)["versionChanges"]!["corrected"]![0]!;
        Assert.Equal(versionId, change["versionId"]!.GetValue<string>());
        Assert.Equal(("Theatrical cut", "Director's cut"), (change["changes"]!["label"]!["from"]!.GetValue<string>(), change["changes"]!["label"]!["to"]!.GetValue<string>()));
        Assert.Null(change["changes"]!["fileSize"]!["from"]);
        Assert.Equal(1920, change["changes"]!["resolution"]!["to"]!["width"]!.GetValue<int>());
        Assert.Null(Entry(await world.Reader.GetAsync<JsonObject>($"/api/web/records/{videoId}/history"), 2)["versionChanges"]);

        // Restoring the earlier revision brings back its title; file versions are not part of a revision, so the
        // correction stays.
        var restore = await world.Admin.PostAsync<JsonObject>($"/api/web/records/{videoId}/history/1/restore/preview", new { });
        Assert.Empty(restore["obstacles"]!.AsArray());
        using (var restored = await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/records/{videoId}/history/1/restore",
            new { currentRevision = restore["currentRevision"]!.GetValue<int>(), previewToken = restore["previewToken"]!.GetValue<string>() }))
        {
            Assert.Equal("published", (await M2Scenario.ReadCreatedAsync<SubmitResultDto>(restored)).Outcome);
        }
        Assert.Equal("Night ferry", (await M2Scenario.RecordAsync(world.Reader, videoId))["title"]!.GetValue<string>());
        Assert.Equal("Director's cut", (await VersionAsync(world.Reader, videoId, versionId)).Label);
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task Two_members_correcting_the_same_version_at_once_conflict_and_exactly_one_correction_applies()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var tess = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tess");
        string[] titles = ["Copper kettle", "Linen sail", "Quartz garden"];
        for (var round = 0; round < titles.Length; round++)
        {
            var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = titles[round] })))["v"];
            var versionId = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(320 + round), "Original");

            // Both start from the same published label and publish directly at the same moment.
            var first = await tara.CreateDraftAsync(Correction(videoId, 1, titles[round], new { versionId, label = "Restored print" }));
            var second = await tess.CreateDraftAsync(Correction(videoId, 1, titles[round], new { versionId, label = "Television edit" }));
            var (firstToken, secondToken) = ((await PreviewAsync(tara, first))["previewToken"]!.GetValue<string>(), (await PreviewAsync(tess, second))["previewToken"]!.GetValue<string>());
            var responses = await Task.WhenAll(TrySubmitAsync(tara, first, firstToken), TrySubmitAsync(tess, second, secondToken));
            var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            var loser = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("merge_conflicts", (await MemberClient.ReadError(loser, HttpStatusCode.Conflict)).Code);
            var (winnerLabel, loserMember, loserDraft, loserLabel) = winner == responses[0]
                ? ("Restored print", tess, second, "Television edit")
                : ("Television edit", tara, first, "Restored print");
            Assert.Equal(winnerLabel, (await VersionAsync(world.Reader, videoId, versionId)).Label);
            Assert.Equal(2, await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT revision FROM records WHERE id = '{videoId}'"));

            // The loser keeps the draft and sees the conflict with both values.
            var resumed = await loserMember.GetAsync<JsonObject>($"/api/web/contributions/drafts/{loserDraft.Id}");
            var conflict = resumed["catalogChanges"]![0]!["conflicts"]!.AsArray().Single()!;
            Assert.Equal(("versionCorrections", $"{versionId}.label", "both_changed"),
                (conflict["field"]!.GetValue<string>(), conflict["item"]!.GetValue<string>(), conflict["kind"]!.GetValue<string>()));
            Assert.Equal((loserLabel, winnerLabel, "Original"),
                (conflict["draft"]!.GetValue<string>(), conflict["current"]!.GetValue<string>(), conflict["base"]!.GetValue<string>()));
            if (round == 0)
            {
                // Resolving in favor of the draft publishes the second correction on top of the first one.
                var resolved = await loserMember.PostAsync<DraftDto>($"/api/web/contributions/drafts/{loserDraft.Id}/resolve", new
                {
                    version = loserDraft.Version,
                    resolutions = new[] { new { @ref = videoId, field = "versionCorrections", item = $"{versionId}.label", choice = "draft" } },
                });
                Assert.Equal("published", (await loserMember.PreviewAndSubmitAsync(resolved)).Outcome);
                Assert.Equal(loserLabel, (await VersionAsync(world.Reader, videoId, versionId)).Label);
            }
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task A_report_decision_that_removes_or_reassigns_the_version_wins_or_loses_against_the_approval_of_its_correction()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var mona = await share.AddModeratorAsync(world.Admin, "mona");
        string[] titles = ["Amber lamp", "Basalt tower", "Cobalt river"];
        var outcomes = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < titles.Length; round++)
        {
            var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = titles[round] })))["v"];
            var hash = HashScenario.Hash(340 + (2 * round));
            var versionId = await world.Carla.AddVersionAsync(videoId, hash, "Original");
            await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(341 + (2 * round)));
            var submissionId = await world.Cleo.SubmitForReviewAsync(Correction(videoId, 1, titles[round], new { versionId, label = "Remastered" }));
            await world.Reader.ReportAsync(videoId, versionId, "Wrong film.");
            var association = await HashScenario.LiveAssociationAsync(share, hash);

            var responses = await Task.WhenAll(
                world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 }),
                mona.TryDecideAsync(association, new { decision = "remove", reason = "Wrong film.", expectArchival = false }));
            // The decision always applies; the approval either came first or finds the version gone.
            Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);
            Assert.Equal("removed", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT state FROM hash_associations WHERE id = {association}"));
            Assert.Equal("published", await HashScenario.RecordStateAsync(share, videoId));
            if (responses[0].StatusCode == HttpStatusCode.OK)
            {
                outcomes.Add("approved_first");
                Assert.Equal("Remastered", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT label FROM video_versions WHERE video_id = '{videoId}' AND id = '{versionId}'"));
            }
            else
            {
                outcomes.Add("decided_first");
                Assert.Equal("merge_conflicts", (await MemberClient.ReadError(responses[0], HttpStatusCode.Conflict)).Code);
                Assert.Equal("Original", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT label FROM video_versions WHERE video_id = '{videoId}' AND id = '{versionId}'"));
                var own = await world.Cleo.OwnAsync(submissionId);
                Assert.Equal("pending", own["status"]!.GetValue<string>());
                Assert.Contains(own["issues"]!["issues"]!.AsArray(), i => i!["code"]!.GetValue<string>() == "merge_conflict" && i["field"]!.GetValue<string>() == "versionCorrections");
                await world.Cleo.WithdrawAsync(submissionId);
            }
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
        Assert.NotEmpty(outcomes);

        // A reassignment while the correction waits: the submission is flagged at once, the author is told, and the
        // approval is refused until the author revises the proposal.
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Delta lighthouse" })))["v"];
        var target = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("t", "video", new { title = "Echo canyon" })))["t"];
        var moved = HashScenario.Hash(360);
        var movedVersion = await world.Carla.AddVersionAsync(video, moved, "Original");
        await world.Carla.AddVersionAsync(video, HashScenario.Hash(361));
        var pending = await world.Cleo.SubmitForReviewAsync(Correction(video, 1, "Delta lighthouse", new { versionId = movedVersion, label = "Remastered" }));
        await world.Reader.ReportAsync(video, movedVersion, "This is the other film.", target);
        await mona.DecideAsync(await HashScenario.LiveAssociationAsync(share, moved), new { decision = "reassign", reason = "Other film.", expectArchival = false, targetVideoId = target });
        var flagged = await world.Cleo.OwnAsync(pending);
        Assert.Contains(flagged["issues"]!["issues"]!.AsArray(), i => i!["code"]!.GetValue<string>() == "merge_conflict");
        Assert.NotEmpty(await world.Cleo.NoticesAsync("submission_conflict", pending));
        Assert.Equal("merge_conflicts", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{pending}/approve", new { revision = 1 }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("Original", (await world.Reader.VisibleVersionsAsync(target))!.Single().Label);
    }

    [Fact]
    [Trait("Case", "M3-08")]
    public async Task A_correction_conflicts_with_a_removal_by_another_edit_and_with_a_value_a_confirmation_filled()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tara = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tara");
        var videoId = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Granite bridge" })))["v"];
        var filledId = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(380));
        var removedId = await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(381), "Workprint");
        await world.Carla.AddVersionAsync(videoId, HashScenario.Hash(382));

        // Carla drafts a correction of a version that Tara then deletes with a direct edit.
        var draft = await world.Carla.CreateDraftAsync(Correction(videoId, 1, "Granite bridge", new { versionId = removedId, label = "Final workprint" }));
        await tara.PublishDirectlyAsync(new { @ref = videoId, type = "video", action = "edit", baseRevision = 1, document = new JsonObject { ["title"] = "Granite bridge" }, removedVersions = new[] { removedId } });
        Assert.Contains("merge_conflict", Codes(await PreviewAsync(world.Carla, draft)));
        var conflict = (await world.Carla.GetAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}"))["catalogChanges"]![0]!["conflicts"]![0]!;
        Assert.Equal(("versionCorrections", removedId, "removed_and_changed"),
            (conflict["field"]!.GetValue<string>(), conflict["item"]!.GetValue<string>(), conflict["kind"]!.GetValue<string>()));
        Assert.Null(conflict["current"]);
        // A removed version cannot be corrected back into existence; keeping the current state drops the correction.
        var refused = await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/resolve", new
        {
            version = draft.Version,
            resolutions = new[] { new { @ref = videoId, field = "versionCorrections", item = removedId, choice = "draft" } },
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("version_removed", refused.Fields!.Single().Code);
        var dropped = await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/resolve", new
        {
            version = draft.Version,
            resolutions = new[] { new { @ref = videoId, field = "versionCorrections", item = removedId, choice = "current" } },
        });
        Assert.Null(dropped["items"]![0]!["versionCorrections"]);
        Assert.Contains("no_changes", Codes(await world.Carla.PostAsync<JsonObject>($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = dropped["version"]!.GetValue<int>() })));

        // Cleo's correction fills a duration that was empty; a confirmation with consent fills it first.
        var submissionId = await world.Cleo.SubmitForReviewAsync(Correction(videoId, 2, "Granite bridge", new { versionId = filledId, durationSeconds = 5400 }));
        var confirmed = await world.Reader.ConfirmAsync(videoId, filledId, new { shareTechnicalDetails = true, durationSeconds = 5300 });
        Assert.Equal(["durationSeconds"], confirmed["filledFields"]!.AsArray().Select(f => f!.GetValue<string>()));
        var flagged = await world.Cleo.OwnAsync(submissionId);
        Assert.Contains(flagged["issues"]!["issues"]!.AsArray(), i => i!["code"]!.GetValue<string>() == "merge_conflict" && i["ref"]!.GetValue<string>() == videoId);
        Assert.Equal("merge_conflicts", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{submissionId}/approve", new { revision = 1 }, HttpStatusCode.Conflict)).Code);
        Assert.Equal(5300, (await VersionAsync(world.Reader, videoId, filledId)).DurationSeconds);

        // The author revises from the published value; the reviewer then approves the correction of the filled value.
        var revised = Correction(videoId, 2, "Granite bridge", new { versionId = filledId, durationSeconds = 5400, previous = new { durationSeconds = 5300 } });
        var revisionPreview = await world.Cleo.PreviewRevisionAsync(submissionId, 1, revised);
        Assert.Equal(5300, revisionPreview["records"]![0]!["versions"]![0]!["published"]!["durationSeconds"]!.GetValue<double>());
        await world.Cleo.ReviseAsync(submissionId, 1, revised);
        await world.Admin.ApproveAsync(submissionId, 2);
        Assert.Equal(5400, (await VersionAsync(world.Reader, videoId, filledId)).DurationSeconds);
    }
}
