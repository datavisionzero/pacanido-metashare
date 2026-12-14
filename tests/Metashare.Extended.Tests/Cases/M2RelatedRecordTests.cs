using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-11: a new video with linked new records is proposed, validated, reviewed, and published as a whole; one invalid
/// part stops the entire proposal; renames and aliases repeat the duplicate checks; a published match needs an
/// explanation; another member's pending match discloses only the kind and the next step.
/// </summary>
public sealed class M2RelatedRecordTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M2-11")]
    public async Task A_new_video_with_linked_new_records_is_reviewed_and_published_as_a_whole()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var existingTag = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "tag", new { name = "Night" })))["new-1"];

        object[] items =
        [
            M2Scenario.Create("new-ada", "person", new { name = "Ada Lovelace" }),
            M2Scenario.Create("new-grace", "person", new { name = "Grace Hopper", alternativeNames = new[] { "Amazing Grace" } }),
            M2Scenario.Create("new-studio", "studio", new { name = "Signal Works", ownerPersonId = "new-ada" }),
            M2Scenario.Create("new-docs", "category", new { name = "Documentary" }),
            M2Scenario.Create("new-night", "category", new { name = "Night recordings", parentId = "new-docs" }),
            M2Scenario.Create("new-genre", "genre", new { name = "Ambient" }),
            M2Scenario.Create("new-source", "source", new { name = "Signal archive" }),
            M2Scenario.Create("new-video", "video", new
            {
                title = "Signal study",
                alternativeTitles = new[] { "Study of a signal" },
                sourceId = "new-source",
                sourceUrl = "https://archive.example/signal-study",
                studioIds = new[] { "new-studio" },
                credits = new object[] { new { personId = "new-grace", role = "Director" }, new { personId = "new-ada", role = "Actor" } },
                categoryIds = new[] { "new-night" },
                genreIds = new[] { "new-genre" },
                tagIds = new[] { existingTag },
            }),
        ];
        var draft = await world.Carla.CreateDraftAsync(items);
        var preview = await world.Carla.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version });
        Assert.Empty(preview["errors"]!.AsArray());
        Assert.Equal(8, preview["records"]!.AsArray().Count);
        Assert.Equal("Night", preview["linkedRecords"]![existingTag]!["name"]!.GetValue<string>());
        var submitted = await world.Carla.PreviewAndSubmitAsync(draft);

        // Linking the published tag neither locks it nor counts as a change to it.
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal(1, (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{existingTag}")).Revision);

        // Reviewers see every record and decide the proposal as a whole: there is no way to edit or pick a subset.
        var detail = await world.Admin.JsonAsync($"/api/web/review/submissions/{submitted.SubmissionId}");
        Assert.Equal(8, detail["comparison"]!.AsArray().Count);
        Assert.Equal(8, detail["items"]!.AsArray().Count);
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch })
        {
            using var response = await world.Admin.SendAsync(method, $"/api/web/review/submissions/{submitted.SubmissionId}", new { items = new[] { items[0] } });
            Assert.False(response.IsSuccessStatusCode);
        }
        var approved = await world.Admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        var ids = approved.RecordIds!;
        Assert.Equal(8, ids.Count);
        Assert.All(ids.Values, id => Assert.DoesNotContain("new-", id, StringComparison.Ordinal));

        // Temporary references became the published IDs, credits are ordered per role, and the hierarchy is linked.
        var video = await world.Reader.RecordAsync(ids["new-video"]);
        Assert.Equal(ids["new-source"], video["sourceId"]!.GetValue<string>());
        Assert.Equal([ids["new-studio"]], video["studioIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal([$"Actor:{ids["new-ada"]}", $"Director:{ids["new-grace"]}"],
            video["credits"]!.AsArray().Select(c => $"{c!["role"]!.GetValue<string>()}:{c["personId"]!.GetValue<string>()}"));
        Assert.Equal([ids["new-night"]], video["categoryIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal([existingTag], video["tagIds"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(ids["new-ada"], (await world.Reader.RecordAsync(ids["new-studio"]))["ownerPersonId"]!.GetValue<string>());
        Assert.Equal(ids["new-docs"], (await world.Reader.RecordAsync(ids["new-night"]))["parentId"]!.GetValue<string>());

        // The derived name and link rows agree with the documents, and alternative names are searchable.
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
        var people = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/people?q=Amazing");
        Assert.Equal(ids["new-grace"], Assert.Single(people.Items)["id"]!.GetValue<string>());
        var candidates = await world.Reader.JsonAsync("/api/web/records/search?type=category&q=Night");
        var candidate = Assert.Single(candidates["items"]!.AsArray())!;
        Assert.Equal((ids["new-night"], "In Documentary"), (candidate["id"]!.GetValue<string>(), candidate["context"]!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M2-11")]
    public async Task One_invalid_part_stops_the_whole_proposal_and_every_error_is_reported_per_record_and_field()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var tag = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("new-1", "tag", new { name = "Night" })))["new-1"];
        var before = await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions");

        var draft = await world.Carla.CreateDraftAsync(
            M2Scenario.Create("new-video", "video", new
            {
                title = "Signal study",
                studioIds = new[] { "new-missing" },
                credits = new object[] { new { personId = "new-ada", role = "Producer" } },
                genreIds = new[] { tag },
            }),
            M2Scenario.Create("new-ada", "person", new { name = "Ada Lovelace", alternativeNames = new[] { "ada lovelace" } }),
            M2Scenario.Create("new-loop", "category", new { name = "Loop", parentId = "new-loop" }),
            M2Scenario.Create("new-fine", "tag", new { name = "Perfectly valid" }));
        var preview = await world.Carla.PreviewAsync(draft);
        Assert.Null(preview.PreviewToken);
        var errors = preview.Errors.Select(e => (e.Ref, e.Field, e.Code)).ToList();
        Assert.Contains(("new-video", "credits[0].role", "invalid_role"), errors);
        Assert.Contains(errors, e => e.Ref == "new-video" && e.Field!.StartsWith("studioIds", StringComparison.Ordinal) && e.Code == "unknown_reference");
        Assert.Contains(errors, e => e.Ref == "new-video" && e.Field!.StartsWith("genreIds", StringComparison.Ordinal) && e.Code == "wrong_type");
        Assert.Contains(errors, e => e.Ref == "new-ada" && e.Field!.StartsWith("alternativeNames", StringComparison.Ordinal) && e.Code == "duplicate_name");
        Assert.Contains(errors, e => e.Ref == "new-loop" && e.Field == "parentId" && e.Code == "self_link");
        Assert.DoesNotContain(errors, e => e.Ref == "new-fine");

        // Nothing can be submitted, and nothing reached the catalog.
        Assert.Equal("preview_outdated", (await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit",
            new { version = draft.Version, previewToken = "none" }, HttpStatusCode.Conflict)).Code);
        Assert.Equal(before, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"));
    }

    [Fact]
    [Trait("Case", "M2-11")]
    public async Task A_published_match_needs_an_explanation_and_renames_and_aliases_repeat_the_check()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("ada", "person", new { name = "Ada Lovelace", alternativeNames = new[] { "Countess of Lovelace" } }),
            M2Scenario.Create("muller", "person", new { name = "Jürgen Müller" }),
            M2Scenario.Create("grace", "person", new { name = "Grace Hopper" }));

        // A typo, an umlaut spelling, and a published alternative name all match.
        foreach (var (name, expected, matched) in new[]
        {
            ("Ada Lovelcae", ids["ada"], "Ada Lovelace"),
            ("Juergen Mueller", ids["muller"], "Jürgen Müller"),
            ("countess of lovelace", ids["ada"], "Countess of Lovelace"),
        })
        {
            var preview = await world.Carla.PostJsonAsync("/api/web/contributions/drafts/" + (await world.Carla.CreateDraftAsync(
                M2Scenario.Create("new-1", "person", new { name }))).Id + "/preview", new { version = 1 });
            var error = Assert.Single(preview["errors"]!.AsArray())!;
            Assert.Equal(("new-1", "explanation", "explanation_required"), (error["ref"]!.GetValue<string>(), error["field"]!.GetValue<string>(), error["code"]!.GetValue<string>()));
            var flag = Assert.Single(preview["duplicates"]!.AsArray())!;
            Assert.True(flag["explanationRequired"]!.GetValue<bool>());
            var match = Assert.Single(flag["matches"]!.AsArray())!;
            Assert.Equal(("published_record", expected, matched),
                (match["kind"]!.GetValue<string>(), match["recordId"]!.GetValue<string>(), match["matchedName"]!.GetValue<string>()));
            await DiscardDraftsAsync(world.Carla);
        }

        // An unrelated name does not match.
        var unrelated = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(M2Scenario.Create("new-1", "person", new { name = "Mary Somerville" })));
        Assert.Empty(unrelated.Errors);
        await DiscardDraftsAsync(world.Carla);

        // With an explanation the proposal goes to review, flagged, and the reviewer sees the match and the reason.
        var explained = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("new-1", "person", new { name = "Ada Lovelcae" }, explanation: "A different person with a similar name."));
        var mine = await world.Carla.GetAsync<JsonObject>("/api/web/contributions/submissions");
        Assert.True(mine["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == explained)!["hasPotentialDuplicates"]!.GetValue<bool>());
        var queueItem = (await world.Admin.JsonAsync("/api/web/review/submissions"))["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == explained)!;
        Assert.True(queueItem["hasPotentialDuplicates"]!.GetValue<bool>());
        var review = await world.Admin.JsonAsync($"/api/web/review/submissions/{explained}");
        var reviewFlag = Assert.Single(review["duplicates"]!.AsArray())!;
        Assert.Equal(("A different person with a similar name.", ids["ada"]),
            (reviewFlag["explanation"]!.GetValue<string>(), reviewFlag["matches"]![0]!["recordId"]!.GetValue<string>()));
        Assert.Equal("1", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT jsonb_array_length(duplicates)::text FROM submission_revisions WHERE submission_id = '{explained}'"));

        // Renaming a published record or adding an alias repeats the check.
        foreach (var document in new object[] { new { name = "Ada Lovelace" }, new { name = "Grace Hopper", alternativeNames = new[] { "Countess of Lovelace" } } })
        {
            var edit = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(M2Scenario.Edit(ids["grace"], "person", 1, document)));
            var issue = Assert.Single(edit.Errors);
            Assert.Equal((ids["grace"], "explanation_required"), (issue.Ref, issue.Code));
            await DiscardDraftsAsync(world.Carla);
        }

        // A description-only edit of a record whose existing name matches does not repeat it.
        var unchangedName = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(M2Scenario.Edit(ids["muller"], "person", 1, new { name = "Jürgen Müller", description = "Sound engineer" })));
        Assert.Empty(unchangedName.Errors);
    }

    [Fact]
    [Trait("Case", "M2-11")]
    public async Task A_pending_match_discloses_only_the_kind_and_next_step_and_the_unique_index_decides_at_publication()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var carla = await world.Carla.SubmitForReviewAsync(
            M2Scenario.Create("new-1", "person", new { name = "Mary Somerville" }),
            M2Scenario.Create("new-2", "studio", new { name = "Night Works" }));

        var draft = await world.Cleo.CreateDraftAsync(
            M2Scenario.Create("new-1", "person", new { name = "Mary Somervile" }),
            M2Scenario.Create("new-2", "studio", new { name = "night works" }));
        var preview = await world.Cleo.PostJsonAsync($"/api/web/contributions/drafts/{draft.Id}/preview", new { version = 1 });
        Assert.Empty(preview["errors"]!.AsArray());
        Assert.NotNull(preview["previewToken"]);
        var flags = preview["duplicates"]!.AsArray();
        Assert.Equal(2, flags.Count);
        foreach (var flag in flags)
        {
            Assert.False(flag!["explanationRequired"]!.GetValue<bool>());
            var match = Assert.Single(flag["matches"]!.AsArray())!.AsObject();
            Assert.Equal(("pending_submission", "retry_after_review"), (match["kind"]!.GetValue<string>(), match["nextStep"]!.GetValue<string>()));
            Assert.Equal(["kind", "nextStep", "strength"], match.Select(p => p.Key).Order());
        }
        var text = preview.ToJsonString();
        foreach (var secret in new[] { carla.ToString(), "carla", "Mary Somerville", "Night Works" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        // Cleo may submit; the reviewer sees which submission matches.
        var cleo = (await world.Cleo.PreviewAndSubmitAsync(draft)).SubmissionId!.Value;
        var review = await world.Admin.JsonAsync($"/api/web/review/submissions/{cleo}");
        Assert.Contains(review["duplicates"]!.AsArray(), f => f!["matches"]![0]!["submissionId"]!.GetValue<Guid>() == carla);
        var authorView = await world.Cleo.JsonAsync($"/api/web/contributions/submissions/{cleo}");
        Assert.DoesNotContain(carla.ToString(), authorView.ToJsonString(), StringComparison.Ordinal);

        // The first approval wins the unique studio name; the second proposal stays open with the conflict.
        await world.Admin.ApproveAsync(carla, 1);
        using var second = await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{cleo}/approve", new { revision = 1 });
        Assert.False(second.IsSuccessStatusCode);
        Assert.Contains("name_taken", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("pending", (await world.Cleo.JsonAsync($"/api/web/contributions/submissions/{cleo}"))["status"]!.GetValue<string>());
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    [Fact]
    [Trait("Case", "M2-11")]
    public async Task File_versions_in_a_proposal_reuse_an_identical_live_association_and_a_hash_live_elsewhere_keeps_it_open()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("v1", "video", new { title = "Signal study" }),
            M2Scenario.Create("v2", "video", new { title = "Relay notes" }));
        await world.Carla.AddVersionAsync(ids["v1"], new { oshash = PacanidoFixture.KnownOsHash, label = "320 px" });

        // The same hash on the same video is reused.
        var reuse = await world.Carla.CreateDraftAsync(new
        {
            @ref = ids["v1"],
            type = "video",
            action = "edit",
            baseRevision = 1,
            document = new { title = "Signal study (cut)" },
            versions = new[] { new { oshash = PacanidoFixture.KnownOsHash } },
        });
        var reused = await world.Carla.PostJsonAsync($"/api/web/contributions/drafts/{reuse.Id}/preview", new { version = 1 });
        Assert.Empty(reused["errors"]!.AsArray());
        Assert.Equal("already_live", reused["records"]![0]!["versions"]![0]!["status"]!.GetValue<string>());
        await DiscardDraftsAsync(world.Carla);

        // A hash live on another video is refused in the preview.
        var elsewhere = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(new
        {
            @ref = "new-1",
            type = "video",
            action = "create",
            document = new { title = "Beacon" },
            versions = new[] { new { oshash = PacanidoFixture.KnownOsHash } },
        }));
        Assert.Contains(elsewhere.Errors, e => e.Code == "hash_conflict");
        await DiscardDraftsAsync(world.Carla);

        // A hash that goes live elsewhere while the proposal waits keeps the proposal open as a conflict.
        var hash = PacanidoFixture.NewUnknownOsHash();
        var submission = await world.Carla.SubmitForReviewAsync(new
        {
            @ref = "new-1",
            type = "video",
            action = "create",
            document = new { title = "Beacon" },
            versions = new[] { new { oshash = hash, label = "1080p" } },
        });
        await world.Cleo.AddVersionAsync(ids["v2"], new { oshash = hash });
        using (var refused = await world.Admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submission}/approve", new { revision = 1 }))
        {
            Assert.Equal("hash_conflict", (await MemberClient.ReadError(refused, HttpStatusCode.Conflict)).Code);
        }
        Assert.Equal("pending", (await world.Carla.JsonAsync($"/api/web/contributions/submissions/{submission}"))["status"]!.GetValue<string>());
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM records WHERE type = 'video' AND document->>'title' = 'Relay notes'"));

        // Revising without the version lets the reviewer approve.
        await world.Carla.ReviseAsync(submission, 1, M2Scenario.Create("new-1", "video", new { title = "Beacon" }));
        var approved = await world.Admin.ApproveAsync(submission, 2);
        Assert.Empty((await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{approved.RecordIds!["new-1"]}")).Versions!);
        await M2Scenario.AssertIndexMatchesDocumentsAsync(share);
    }

    private static async Task DiscardDraftsAsync(MemberClient member)
    {
        foreach (var draft in (await member.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items)
        {
            using var response = await member.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{draft.Id}");
            await MemberClient.Expect(response, HttpStatusCode.NoContent);
        }
    }
}
