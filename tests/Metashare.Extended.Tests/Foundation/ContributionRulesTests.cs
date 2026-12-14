using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Cases;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>Drafts, preview, submission, locks, review decisions, direct publication, and standalone versions.</summary>
public sealed class ContributionRulesTests(PostgresFixture postgres)
{
    [Fact]
    public async Task A_stale_save_cannot_overwrite_a_draft_and_any_edit_invalidates_the_preview()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var member = world.Contributor;
        var draft = await member.CreateDraftAsync(CatalogScenario.NewVideo("First title"));
        var path = $"/api/web/contributions/drafts/{draft.Id}";

        share.Clock.Advance(TimeSpan.FromHours(1));
        var saved = await Put(member, path, 1, CatalogScenario.NewVideo("Second title"));
        Assert.Equal(2, saved.Version);
        Assert.Equal(TestShare.Epoch.AddHours(1).AddDays(30), saved.ExpiresAt);
        var stale = await member.FailAsync(HttpMethod.Put, path, new { version = 1, items = new[] { CatalogScenario.NewVideo("Lost update") } }, HttpStatusCode.Conflict);
        Assert.Equal("draft_conflict", stale.Code);
        Assert.Equal(2, stale.Details!["currentVersion"].GetInt32());
        Assert.Equal("Second title", (await member.GetAsync<DraftDto>(path)).Items[0].Document["title"]!.GetValue<string>());

        // Saving unchanged content keeps the version and the retention deadline.
        share.Clock.Advance(TimeSpan.FromHours(1));
        var unchanged = await Put(member, path, 2, CatalogScenario.NewVideo("Second title"));
        Assert.Equal((2, saved.ExpiresAt), (unchanged.Version, unchanged.ExpiresAt));

        // A preview token is bound to the draft version.
        var preview = await member.PreviewAsync(saved);
        var edited = await Put(member, path, 2, CatalogScenario.NewVideo("Third title"));
        foreach (var version in new[] { 2, 3 })
        {
            Assert.Equal("preview_outdated", (await member.FailAsync(HttpMethod.Post, $"{path}/submit",
                new { version, previewToken = preview.PreviewToken }, HttpStatusCode.Conflict)).Code);
        }
        Assert.Equal("preview_outdated", (await member.FailAsync(HttpMethod.Post, $"{path}/submit",
            new { version = 3, previewToken = "forged-token" }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("draft_conflict", (await member.FailAsync(HttpMethod.Post, $"{path}/preview", new { version = 2 }, HttpStatusCode.Conflict)).Code);
        var submitted = await member.PreviewAndSubmitAsync(edited);
        Assert.Equal("submitted", submitted.Outcome);
        Assert.Equal("draft_not_found", (await member.FailAsync(HttpMethod.Get, path, null, HttpStatusCode.NotFound)).Code);

        // Deleting a draft removes it for good.
        var other = await member.CreateDraftAsync(CatalogScenario.NewVideo("Discard me"));
        using (var deleted = await member.SendAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{other.Id}"))
        {
            await MemberClient.Expect(deleted, HttpStatusCode.NoContent);
        }
        Assert.Empty((await member.GetAsync<DraftListDto>("/api/web/contributions/drafts")).Items);
    }

    [Fact]
    public async Task Preview_reports_field_errors_and_warnings_and_withholds_the_token()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var draft = await world.Contributor.CreateDraftAsync(new
        {
            @ref = "new-1",
            type = "video",
            action = "create",
            document = new JsonObject
            {
                ["title"] = "   ",
                ["description"] = new string('x', 5001),
                ["publishedOn"] = "2026-02-30",
                ["sourceUrl"] = "ftp://example.org/clip",
                ["studios"] = new JsonArray("s1"),
            },
        }, new
        {
            @ref = "new-2",
            type = "video",
            action = "create",
            document = new JsonObject { ["title"] = new string('t', 256), ["recordedOn"] = "2026-03-02", ["publishedOn"] = "2026-03-01" },
        });
        var preview = await world.Contributor.PreviewAsync(draft);
        Assert.Null(preview.PreviewToken);
        Assert.Equal(
            ["new-1.description:length", "new-1.publishedOn:invalid_date", "new-1.sourceUrl:invalid_url", "new-1.studios:unknown_field", "new-1.title:required", "new-2.title:length"],
            preview.Errors.Select(e => $"{e.Ref}.{e.Field}:{e.Code}").Order(StringComparer.Ordinal));
        Assert.Equal("recorded_after_published", Assert.Single(preview.Warnings).Code);

        // Structure is checked when saving: types, actions, references, and base revisions.
        var invalid = await world.Contributor.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts", new
        {
            items = new object[]
            {
                new { @ref = "new-1", type = "film", action = "create", document = new { title = "x" } },
                new { @ref = "new-1", type = "video", action = "delete", document = new { title = "x" } },
                new { @ref = "bad ref", type = "video", action = "edit", document = new { title = "x" } },
            },
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(
            ["items[0].type:invalid_type", "items[1].action:invalid_action", "items[1].ref:duplicate_ref", "items[2].baseRevision:required", "items[2].ref:invalid_ref"],
            invalid.Fields!.Select(f => $"{f.Field}:{f.Code}").Order(StringComparer.Ordinal));
        Assert.Equal("required", (await world.Contributor.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = Array.Empty<object>() }, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.Equal("record_not_found", (await world.Contributor.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { CatalogScenario.EditVideo("missingrecord", 1, new JsonObject { ["title"] = "x" }) } }, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);

        // Readers cannot contribute.
        Assert.Equal("forbidden", (await world.Reader.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { CatalogScenario.NewVideo("Reader video") } }, HttpStatusCode.Forbidden)).Code);
    }

    [Fact]
    public async Task An_edit_locks_its_record_while_a_file_version_still_goes_live_and_both_changes_coexist()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var editor = await share.AddMemberAsync(world.Admin, "contributor", "eddie");
        using var api = share.NewApiClient(world.ReaderKey);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal studdy", new { publishedOn = "2026-02-28" });

        // An edit of the title is submitted and locks the video.
        var edit = await editor.CreateDraftAsync(CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = "Signal study", ["publishedOn"] = "2026-02-28" }));
        var preview = await editor.PreviewAsync(edit);
        var change = Assert.Single(Assert.Single(preview.Records).Changes);
        Assert.Equal(("title", "changed", "Signal studdy", "Signal study"), (change.Field, change.Kind, change.Before!.GetValue<string>(), change.After!.GetValue<string>()));
        Assert.Equal("Edit", preview.Records[0].Label);
        var submitted = await editor.PreviewAndSubmitAsync(edit);
        Assert.Equal("open_submission", (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Lock!.Kind);

        // A second edit of the same record is blocked by the lock, before and at submission.
        var blocked = await world.Contributor.CreateDraftAsync(CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = "Other title" }));
        Assert.Equal("record_locked", Assert.Single((await world.Contributor.PreviewAsync(blocked)).Errors).Code);

        // A standalone version goes live during the lock and leaves the metadata revision unchanged.
        var (status, added, _) = await world.Contributor.AddVersionAsync(videoId, new { oshash = PacanidoFixture.KnownOsHash, fileSize = 672100, width = 320, height = 180, durationSeconds = 4.5 });
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal((672100L, 320, 180, 4.5), (added!.Version.FileSize!.Value, added.Version.Width!.Value, added.Version.Height!.Value, added.Version.DurationSeconds!.Value));
        Assert.Equal(1, (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Revision);
        Assert.Equal("Signal studdy", (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Match!["document"]!["video"]!["title"]!.GetValue<string>());

        // Approval applies the title to the current record and keeps the independent version.
        await world.Admin.ApproveAsync(submitted.SubmissionId!.Value, 1);
        var detail = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}");
        Assert.Equal((2, "Signal study", "eddie"), (detail.Revision, detail.Document["title"]!.GetValue<string>(), detail.Attribution.Author!.Username));
        Assert.Null(detail.Lock);
        Assert.Equal(added.Version.Id, Assert.Single(detail.Versions!).Id);
        var match = (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Match!;
        Assert.Equal("Signal study", match["document"]!["video"]!["title"]!.GetValue<string>());
        Assert.Null(match["document"]!["versions"]![0]!["fileSize"]);

        // The blocked draft changed the title the approval also changed: the merge asks the author to decide.
        var conflicted = await world.Contributor.PreviewAsync(blocked);
        Assert.Equal(("merge_conflict", "title"), (Assert.Single(conflicted.Errors).Code, conflicted.Errors[0].Field));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_revisions"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM record_locks"));
    }

    [Fact]
    public async Task Trusted_roles_publish_directly_while_the_share_allows_it()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var trusted = await share.AddMemberAsync(world.Admin, "trusted_contributor", "tess");

        var draft = await trusted.CreateDraftAsync(CatalogScenario.NewVideo("Relay notes", extra: new { publishedOn = "2026-03-14" }));
        Assert.Equal("publish_now", (await trusted.PreviewAsync(draft)).Outcome);
        var published = await trusted.PreviewAndSubmitAsync(draft);
        Assert.Equal("published", published.Outcome);
        Assert.Null(published.SubmissionId);
        var detail = await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{published.RecordIds!["new-1"]}");
        Assert.Equal(("direct", "tess"), (detail.Attribution.Kind, detail.Attribution.Author!.Username));
        Assert.Null(detail.Attribution.Reviewer);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM submissions"));

        // A trusted member's version is exact even with a confirmation threshold.
        await DatabaseSnapshot.ScalarAsync<int>(share.Database, "UPDATE share_settings SET value = '2' WHERE key = 'matches.minimum_confirmations' RETURNING 0");
        var (_, version, _) = await trusted.AddVersionAsync(published.RecordIds["new-1"], new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal("exact", version!.Version.Confidence);
        var (_, contributed, _) = await world.Contributor.AddVersionAsync(published.RecordIds["new-1"], new { oshash = PacanidoFixture.NewUnknownOsHash() });
        Assert.Equal("probable", contributed!.Version.Confidence);

        // With direct publication turned off, the same member's edits enter the review queue.
        await DatabaseSnapshot.ScalarAsync<int>(share.Database, "UPDATE share_settings SET value = 'false' WHERE key = 'contributions.direct_publication' RETURNING 0");
        var queued = await trusted.CreateDraftAsync(CatalogScenario.NewVideo("Queued video"));
        Assert.Equal("submit_for_review", (await trusted.PreviewAsync(queued)).Outcome);
        Assert.Equal("submitted", (await trusted.PreviewAndSubmitAsync(queued)).Outcome);
    }

    [Fact]
    public async Task Authors_cannot_decide_their_own_submission_and_a_rejection_needs_a_reason()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        await DatabaseSnapshot.ScalarAsync<int>(share.Database, "UPDATE share_settings SET value = 'false' WHERE key = 'contributions.direct_publication' RETURNING 0");

        // The sole Administrator cannot approve their own submission.
        var own = await world.Admin.PreviewAndSubmitAsync(await world.Admin.CreateDraftAsync(CatalogScenario.NewVideo("Admin video")));
        var detail = await world.Admin.GetAsync<ReviewDetailDto>($"/api/web/review/submissions/{own.SubmissionId}");
        Assert.Equal((false, "own_submission"), (detail.CanDecide, detail.CannotDecideReason));
        Assert.Equal("own_submission", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{own.SubmissionId}/approve",
            new { revision = 1 }, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("own_submission", (await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{own.SubmissionId}/reject",
            new { revision = 1, reason = "Not mine to decide" }, HttpStatusCode.Forbidden)).Code);
        Assert.Equal(1, (await world.Admin.GetAsync<HomeDto>("/api/web/home")).Tasks.OwnPending);

        // Only reviewers see the queue.
        Assert.Equal("forbidden", (await world.Contributor.FailAsync(HttpMethod.Get, "/api/web/review/submissions", null, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("forbidden", (await world.Reader.FailAsync(HttpMethod.Get, "/api/web/review/submissions", null, HttpStatusCode.Forbidden)).Code);
        Assert.Null((await world.Contributor.GetAsync<HomeDto>("/api/web/home")).Tasks.PendingReview);

        // A rejection needs a reason of at most 2,000 characters and releases the locks.
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        var edit = await world.Contributor.PreviewAndSubmitAsync(
            await world.Contributor.CreateDraftAsync(CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = "Signal study (rough cut)" })));
        Assert.Equal(1, (await world.Admin.GetAsync<HomeDto>("/api/web/home")).Tasks.PendingReview);
        var rejectPath = $"/api/web/review/submissions/{edit.SubmissionId}/reject";
        Assert.Equal("required", (await world.Admin.FailAsync(HttpMethod.Post, rejectPath, new { revision = 1, reason = "  " }, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.Equal("length", (await world.Admin.FailAsync(HttpMethod.Post, rejectPath, new { revision = 1, reason = new string('r', 2001) }, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);
        Assert.Equal("stale_decision", (await world.Admin.FailAsync(HttpMethod.Post, rejectPath, new { revision = 2, reason = "Wrong revision" }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("rejected", (await world.Admin.PostAsync<DecisionResultDto>(rejectPath, new { revision = 1, reason = "The cut is not part of the title." })).Status);
        var after = await world.Admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{edit.SubmissionId}/approve", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal(("stale_decision", "rejected"), (after.Code, after.Details!["status"].GetString()));
        Assert.Null((await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Lock);
        Assert.Equal("Signal study", (await world.Reader.GetAsync<RecordDetailDto>($"/api/web/records/{videoId}")).Document["title"]!.GetValue<string>());

        var rejected = await world.Contributor.GetAsync<SubmissionDto>($"/api/web/contributions/submissions/{edit.SubmissionId}");
        Assert.Equal(("rejected", "The cut is not part of the title."), (rejected.Status, rejected.Decision!.Reason));
        Assert.Equal("changed", Assert.Single(Assert.Single(rejected.Comparison!).Changes).Kind);
        Assert.Single((await world.Contributor.GetAsync<SubmissionListDto>("/api/web/contributions/submissions?status=rejected")).Items);
        Assert.Equal("invalid_status", (await world.Contributor.FailAsync(HttpMethod.Get, "/api/web/contributions/submissions?status=lost", null, HttpStatusCode.BadRequest)).Code);
    }

    [Fact]
    public async Task One_draft_per_author_and_record_and_unique_names_per_type()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var videoId = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");

        var first = await world.Contributor.CreateDraftAsync(CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = "Signal study I" }));
        var second = await world.Contributor.FailAsync(HttpMethod.Post, "/api/web/contributions/drafts",
            new { items = new[] { CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = "Signal study II" }) } }, HttpStatusCode.Conflict);
        Assert.Equal("draft_exists", second.Code);
        Assert.Equal(first.Id, second.Details!["draftId"].GetGuid());
        // Another member's draft of the same record is unaffected.
        await world.Admin.CreateDraftAsync(CatalogScenario.EditVideo(videoId, 1, new JsonObject { ["title"] = "Signal study (admin)" }));

        // Studio names are unique regardless of case; people may share names once the author explains the difference.
        var studio = await world.Admin.PreviewAndSubmitAsync(await world.Admin.CreateDraftAsync(
            new { @ref = "new-1", type = "studio", action = "create", document = new { name = "Signal Works" } },
            new { @ref = "new-2", type = "person", action = "create", document = new { name = "Signal operator" } }));
        Assert.Equal("published", studio.Outcome);
        var duplicate = await world.Admin.CreateDraftAsync(
            new { @ref = "new-1", type = "studio", action = "create", document = new { name = "  signal works " } },
            new { @ref = "new-2", type = "person", action = "create", document = new { name = "Signal operator" }, explanation = "A different operator who shares the name." });
        var errors = (await world.Admin.PreviewAsync(duplicate)).Errors;
        Assert.Equal(("new-1", "name", "name_taken"), (Assert.Single(errors).Ref, errors[0].Field, errors[0].Code));
        var people = await world.Reader.GetAsync<CatalogPageDto>("/api/web/catalog/people");
        Assert.Equal("Signal operator", Assert.Single(people.Items)["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Standalone_versions_validate_input_and_refuse_a_hash_of_another_video()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M1World.CreateAsync(share);
        var signal = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Signal study");
        var relay = await CatalogScenario.PublishVideoAsync(world.Contributor, world.Admin, "Relay notes");
        await world.Contributor.AddVersionAsync(signal, new { oshash = PacanidoFixture.KnownOsHash });

        var (status, _, error) = await world.Contributor.AddVersionAsync(relay, new { oshash = PacanidoFixture.KnownOsHash });
        Assert.Equal((HttpStatusCode.Conflict, "hash_conflict"), (status, error!.Code));
        using (var api = share.NewApiClient(world.ReaderKey))
        {
            Assert.Equal(signal, (await SourceApi.LookupAsync(api, PacanidoFixture.KnownOsHash)).Match!["document"]!["video"]!["id"]!.GetValue<string>());
        }

        var invalid = await world.Contributor.AddVersionAsync(relay, new
        {
            oshash = PacanidoFixture.KnownOsHash.ToUpperInvariant(),
            label = new string('l', 101),
            fileSize = 0,
            width = -1,
            height = 0,
            durationSeconds = -2.0,
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.Status);
        Assert.Equal(["durationSeconds", "fileSize", "height", "label", "oshash", "width"], invalid.Error!.Fields!.Select(f => f.Field).Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await world.Contributor.AddVersionAsync("missingvideo", new { oshash = PacanidoFixture.NewUnknownOsHash() })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await world.Reader.AddVersionAsync(relay, new { oshash = PacanidoFixture.NewUnknownOsHash() })).Status);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM hash_associations"));

        // A version needs a video: other record types refuse it.
        var person = await world.Admin.PreviewAndSubmitAsync(await world.Admin.CreateDraftAsync(
            new { @ref = "new-1", type = "person", action = "create", document = new { name = "Archive curator" } }));
        Assert.Equal(HttpStatusCode.NotFound, (await world.Contributor.AddVersionAsync(person.RecordIds!["new-1"], new { oshash = PacanidoFixture.NewUnknownOsHash() })).Status);
    }

    private static async Task<DraftDto> Put(MemberClient member, string path, int version, params object[] items)
    {
        using var response = await member.SendAsync(HttpMethod.Put, path, new { version, items });
        return await MemberClient.Read<DraftDto>(response);
    }
}
