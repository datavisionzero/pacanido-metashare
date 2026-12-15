using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Profiles;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The profile editor (M3-03) and profile changes (M3-04) through the real web API and the Metadata Source API:
/// a private working copy with preview and publication, a stable custom ID, publisher revisions, the generated
/// profile file, and atomic rejection of incompatible revisions and blocked profile switches.
/// </summary>
public sealed class M3ProfileTests(PostgresFixture postgres)
{
    private static object Person(string reference, object document) => M2Scenario.Create(reference, "person", document);

    [Fact]
    [Trait("Case", "M3-03")]
    public async Task Customizing_standard_gives_a_stable_id_and_revisions_that_advance_only_with_a_changed_definition()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        using var api = share.NewApiClient((await admin.CreateApiKeyAsync("Profile check")).Secret);

        // Standard is active and read-only; only Administrators edit profiles, every member can read the active one.
        Assert.Equal(StandardProfile.Id, (await world.Reader.ActiveProfileAsync())["id"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, await admin.StatusAsync(HttpMethod.Get, ProfileScenario.DraftPath));
        Assert.Equal(HttpStatusCode.Forbidden, await world.Carla.StatusAsync(HttpMethod.Post, ProfileScenario.DraftPath, new { }));
        Assert.Equal("profile_read_only", (await admin.FailAsync(HttpMethod.Post, ProfileScenario.DraftPath, new { mode = "edit" }, HttpStatusCode.Conflict)).Code);

        // Customize starts a private working copy of Standard with a new ID.
        var draft = await admin.StartProfileDraftAsync();
        var id = draft["profileId"]!.GetValue<string>();
        Assert.StartsWith("metashare.", id, StringComparison.Ordinal);
        Assert.True(ProfileRules.IsValidId(id));
        Assert.Equal("customize", draft["mode"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(StandardProfile.Definition(), draft["definition"]));
        Assert.Equal("profile_draft_exists", (await admin.FailAsync(HttpMethod.Post, ProfileScenario.DraftPath, new { }, HttpStatusCode.Conflict)).Code);

        // Saving checks the version and never accepts an ID or a publisher revision; format problems are listed per path.
        var invalid = StandardProfile.Definition();
        invalid["labels"]!["videos.rating"] = "Rating";
        var saved = await admin.SaveProfileDraftAsync(new { version = 1, name = "Film archive", definition = invalid });
        Assert.Equal(2, ProfileScenario.Version(saved));
        Assert.Equal(("definition.labels.videos.rating", "unknown_profile_field"), Assert.Single(ProfileScenario.Errors(saved)));
        Assert.Equal("profile_draft_conflict", (await admin.FailAsync(HttpMethod.Put, ProfileScenario.DraftPath, new { version = 1, name = "Other" }, HttpStatusCode.Conflict)).Code);
        var withId = await admin.FailAsync(HttpMethod.Put, ProfileScenario.DraftPath, new { version = 2, id = "org.example.mine", publisherRevision = 7 }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal([("id", "unknown_field"), ("publisherRevision", "unknown_field")], withId.Fields!.Select(f => (f.Field, f.Code)).Order());
        var blocked = await admin.PreviewProfileAsync(2);
        Assert.Null(blocked["previewToken"]);
        Assert.Contains(("definition.labels.videos.rating", "unknown_profile_field"), ProfileScenario.Errors(blocked));

        // The draft affects nothing until it is published.
        saved = await admin.SaveProfileDraftAsync(new { version = 2, definition = ProfileScenario.FilmDefinition() });
        Assert.Empty(ProfileScenario.Errors(saved));
        Assert.Equal(StandardProfile.Id, (await world.Carla.ActiveProfileAsync())["id"]!.GetValue<string>());
        Assert.Equal(["*"], (await ProfileScenario.CapabilitiesAsync(api))["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));
        var refused = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(Person("new-1", new { name = "Ada", externalId1 = "nm1" })));
        Assert.Equal("field_not_enabled", Assert.Single(refused.Errors).Code);

        // The preview shows identities, changes, warnings, impact, and the resulting forms.
        var preview = await admin.PreviewProfileAsync(3);
        Assert.Empty(ProfileScenario.Errors(preview));
        Assert.Equal((StandardProfile.Id, id, 1), (preview["current"]!["id"]!.GetValue<string>(), preview["next"]!["id"]!.GetValue<string>(), preview["next"]!["publisherRevision"]!.GetValue<int>()));
        Assert.True(preview["switchesProfile"]!.GetValue<bool>());
        Assert.Contains(preview["changes"]!.AsArray(), c => c!["key"]!.GetValue<string>() == "people.externalId1" && c["kind"]!.GetValue<string>() == "added");
        Assert.Equal(["leaving_standard", "libraries_need_update"], preview["warnings"]!.AsArray().Select(w => w!["code"]!.GetValue<string>()).Order());
        var personForm = preview["forms"]!.AsArray().Single(f => f!["recordType"]!.GetValue<string>() == "person")!;
        var gender = personForm["fields"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "genderId")!;
        Assert.Equal(["Female", "Male"], gender["codes"]!.AsArray().Select(c => c!["meaning"]!.GetValue<string>()));

        // A save after the preview makes its token stale, and a forged token never works.
        saved = await admin.SaveProfileDraftAsync(new { version = 3, description = "Films and the people in them." });
        Assert.Equal(4, ProfileScenario.Version(saved));
        Assert.Equal("preview_outdated", (await admin.FailAsync(HttpMethod.Post, $"{ProfileScenario.DraftPath}/publish",
            new { version = 3, previewToken = preview["previewToken"]!.GetValue<string>() }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("preview_outdated", (await admin.FailAsync(HttpMethod.Post, $"{ProfileScenario.DraftPath}/publish",
            new { version = 4, previewToken = "forged" }, HttpStatusCode.Conflict)).Code);
        Assert.Equal(StandardProfile.Id, (await world.Reader.ActiveProfileAsync())["id"]!.GetValue<string>());

        var published = await admin.PublishProfileDraftAsync(4);
        Assert.Equal((id, 1), (published["id"]!.GetValue<string>(), published["publisherRevision"]!.GetValue<int>()));
        Assert.Equal(HttpStatusCode.NoContent, await admin.StatusAsync(HttpMethod.Get, ProfileScenario.DraftPath));
        var capabilities = await ProfileScenario.CapabilitiesAsync(api);
        Assert.Equal([id], capabilities["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal(1, capabilities["profileRevisions"]![id]!.GetValue<int>());

        // The export is the pacanido profile file with the publisher revision and without share requirements.
        var (status, disposition, file) = await world.Reader.DownloadAsync("/api/web/profile/export");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("attachment", disposition, StringComparison.Ordinal);
        Assert.Equal(["definition", "description", "id", "name", "publisherRevision"], file!.Select(p => p.Key).Order());
        Assert.Equal((id, "Film archive", 1), (file!["id"]!.GetValue<string>(), file["name"]!.GetValue<string>(), file["publisherRevision"]!.GetValue<int>()));
        Assert.Equal("imdb", file["definition"]!["externalIds"]!["people.externalId1"]!.GetValue<string>());

        // A name-only change keeps the revision; a changed definition advances it under the same ID.
        var edit = await admin.StartProfileDraftAsync();
        Assert.Equal(("edit", id), (edit["mode"]!.GetValue<string>(), edit["profileId"]!.GetValue<string>()));
        var renamed = await admin.SaveProfileDraftAsync(new { version = 1, name = "Film archive (public)" });
        var renamePreview = await admin.PreviewProfileAsync(ProfileScenario.Version(renamed));
        Assert.False(renamePreview["definitionChanged"]!.GetValue<bool>());
        Assert.Empty(renamePreview["warnings"]!.AsArray());
        Assert.Equal(1, (await admin.PublishProfileDraftAsync(ProfileScenario.Version(renamed)))["publisherRevision"]!.GetValue<int>());
        Assert.Equal("Film archive (public)", (await world.Reader.ActiveProfileAsync())["name"]!.GetValue<string>());

        var next = ProfileScenario.FilmDefinition();
        next["codes"]!["people.genderId"]!["3"] = new JsonObject { ["meaning"] = "Nonbinary" };
        var revised = await admin.PublishProfileAsync(next);
        Assert.Equal((id, 2), (revised["id"]!.GetValue<string>(), revised["publisherRevision"]!.GetValue<int>()));
        Assert.Equal(2, (await ProfileScenario.CapabilitiesAsync(api))["profileRevisions"]![id]!.GetValue<int>());
        Assert.Equal(2, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM profile_revisions WHERE profile_id = '{id}'"));
        Assert.Equal(3, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action = 'profile.published'"));
        // Each entry records only the previous and new revision numbers, never the profile content.
        Assert.Equal(["publisherRevision:null>1", "publisherRevision:1>1", "publisherRevision:1>2"], await DatabaseSnapshot.TakeAsync(share.Database, """
            SELECT string_agg(c->>'key' || ':' || coalesce(c->>'before', 'null') || '>' || coalesce(c->>'after', 'null'), ',')
            FROM audit_log, jsonb_array_elements(changes) c WHERE action = 'profile.published' GROUP BY audit_log.id ORDER BY audit_log.id
            """));
        Assert.Equal(0, await ReviewScenario.CountAsync(share,
            "SELECT count(*) FROM audit_log WHERE action = 'profile.published' AND (changes::text LIKE '%Nonbinary%' OR details::text LIKE '%Nonbinary%')"));

        // There is no import of any kind.
        Assert.False((await admin.SendAsync(HttpMethod.Post, "/api/web/admin/profile/import", new { file })).IsSuccessStatusCode);
        Assert.False((await admin.SendAsync(HttpMethod.Put, "/api/web/admin/profile", new { file })).IsSuccessStatusCode);
        Assert.False((await admin.SendAsync(HttpMethod.Post, "/api/web/admin/profile", new { file })).IsSuccessStatusCode);
    }

    [Fact]
    [Trait("Case", "M3-03")]
    public async Task Source_documents_carry_the_profile_and_revision_only_when_they_use_profile_data()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var profile = await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var id = profile["id"]!.GetValue<string>();
        var videos = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("new-1", "video", new { title = "Engines", externalId1 = "tt0001" }),
            M2Scenario.Create("new-2", "video", new { title = "Looms" }));
        using var api = share.NewApiClient((await world.Admin.CreateApiKeyAsync("Catalog check")).Secret);

        var page = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 100 });
        var engines = page.Items.Single(i => i["video"]!["id"]!.GetValue<string>() == videos["new-1"]);
        Assert.Equal((id, 1), (engines["profileId"]!.GetValue<string>(), engines["profileRevision"]!.GetValue<int>()));
        Assert.Equal("tt0001", engines["video"]!["externalId1"]!.GetValue<string>());
        var looms = page.Items.Single(i => i["video"]!["id"]!.GetValue<string>() == videos["new-2"]);
        Assert.Null(looms["profileId"]);
        Assert.Null(looms["profileRevision"]);
    }

    [Fact]
    [Trait("Case", "M3-04")]
    public async Task Reinterpreted_codes_removed_codes_and_changed_external_systems_are_rejected_atomically()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var id = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        var person = (await admin.PublishDirectlyAsync(Person("new-1", new { name = "Ada", genderId = 2, externalId1 = "nm1" })))["new-1"];

        var draft = await admin.StartProfileDraftAsync("edit");
        var incompatible = ProfileScenario.FilmDefinition();
        incompatible["externalIds"]!["people.externalId1"] = "tmdb";
        incompatible["codes"]!["people.genderId"] = new JsonObject { ["1"] = new JsonObject { ["meaning"] = "Woman" } };
        var saved = await admin.SaveProfileDraftAsync(new { version = ProfileScenario.Version(draft), definition = incompatible });
        var preview = await admin.PreviewProfileAsync(ProfileScenario.Version(saved));
        Assert.Null(preview["previewToken"]);
        Assert.Equal(
        [
            ("definition.codes.people.genderId.1", "code_reinterpreted"), ("definition.codes.people.genderId.2", "code_removed"),
            ("definition.externalIds.people.externalId1", "external_system_changed"),
        ], ProfileScenario.Errors(preview).Order());
        // The preview names the records that use the changed entries.
        Assert.Equal(person, preview["impact"]!["publishedRecords"]!["ids"]![0]!.GetValue<string>());
        Assert.Equal("preview_outdated", (await admin.FailAsync(HttpMethod.Post, $"{ProfileScenario.DraftPath}/publish",
            new { version = ProfileScenario.Version(saved), previewToken = "x" }, HttpStatusCode.Conflict)).Code);

        // Nothing changed: the profile, its revision, the record, and the draft are as before.
        var active = await world.Reader.ActiveProfileAsync();
        Assert.Equal((id, 1), (active["id"]!.GetValue<string>(), active["publisherRevision"]!.GetValue<int>()));
        Assert.Equal("imdb", active["definition"]!["externalIds"]!["people.externalId1"]!.GetValue<string>());
        Assert.Equal(2, (await admin.RecordAsync(person))["genderId"]!.GetValue<int>());
        Assert.Equal(ProfileScenario.Version(saved), ProfileScenario.Version(await admin.GetAsync<JsonObject>(ProfileScenario.DraftPath)));
        (await admin.SendAsync(HttpMethod.Delete, $"{ProfileScenario.DraftPath}?version={ProfileScenario.Version(saved)}")).Dispose();
        Assert.Equal(HttpStatusCode.NoContent, await admin.StatusAsync(HttpMethod.Get, ProfileScenario.DraftPath));
    }

    [Fact]
    [Trait("Case", "M3-04")]
    public async Task A_deprecated_code_survives_unrelated_edits_but_cannot_be_chosen_again()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        var person = (await world.Admin.PublishDirectlyAsync(Person("new-1", new { name = "Ada", genderId = 2 })))["new-1"];

        var deprecated = ProfileScenario.FilmDefinition();
        deprecated["codes"]!["people.genderId"]!["2"]!["deprecated"] = true;
        var revised = await world.Admin.PublishProfileAsync(deprecated);
        Assert.Equal(2, revised["publisherRevision"]!.GetValue<int>());

        // An unrelated correction keeps the deprecated code, with a warning.
        var edit = M2Scenario.Edit(person, "person", 1, new { name = "Ada", genderId = 2, description = "Mathematician" });
        var draft = await world.Carla.CreateDraftAsync(edit);
        var preview = await world.Carla.PreviewAsync(draft);
        Assert.Empty(preview.Errors);
        Assert.Contains(preview.Warnings, w => w.Code == "deprecated_code" && w.Field == "genderId");
        var submission = await world.Carla.PreviewAndSubmitAsync(draft);
        await world.Admin.ApproveAsync(submission.SubmissionId!.Value, 1);
        Assert.Equal(2, (await world.Reader.RecordAsync(person))["genderId"]!.GetValue<int>());

        // A new assignment of the deprecated code is refused.
        var fresh = await world.Carla.PreviewAsync(await world.Carla.CreateDraftAsync(Person("new-1", new { name = "Grace", genderId = 2 })));
        Assert.Equal(("deprecated_code", "genderId"), (Assert.Single(fresh.Errors).Code, fresh.Errors[0].Field));
    }

    [Fact]
    [Trait("Case", "M3-04")]
    public async Task A_profile_switch_is_blocked_by_published_archived_records_and_open_proposals_and_private_drafts_keep_their_context()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var custom = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        var ada = (await admin.PublishDirectlyAsync(Person("new-1", new { name = "Ada", externalId1 = "nm1" })))["new-1"];
        // Cleo's private draft uses the custom profile; drafts never block a switch.
        var cleoDraft = await world.Cleo.CreateDraftAsync(Person("new-1", new { name = "Grace", externalId2 = "Q7" }));
        using var api = share.NewApiClient((await admin.CreateApiKeyAsync("Switch check")).Secret);

        var draft = await admin.StartProfileDraftAsync("standard");
        Assert.True(draft["readOnly"]!.GetValue<bool>());
        Assert.Equal("profile_read_only", (await admin.FailAsync(HttpMethod.Put, ProfileScenario.DraftPath,
            new { version = 1, name = "Changed" }, HttpStatusCode.Conflict)).Code);

        async Task<JsonObject> BlockedAsync()
        {
            var preview = await admin.PreviewProfileAsync(1);
            Assert.Null(preview["previewToken"]);
            Assert.Equal(("profileId", "profile_switch_blocked"), Assert.Single(ProfileScenario.Errors(preview)));
            return preview["impact"]!.AsObject();
        }

        // A published record blocks.
        var impact = await BlockedAsync();
        Assert.Equal((1, ada), (impact["publishedRecords"]!["count"]!.GetValue<int>(), impact["publishedRecords"]!["ids"]![0]!.GetValue<string>()));

        // An archived record blocks too. Archived corrections resolve the dependency explicitly: the obsolete external ID
        // is removed from the archived record without republishing it, and its claim is released.
        await admin.ArchiveAsync(ada, "Duplicate entry pending review.");
        impact = await BlockedAsync();
        Assert.Equal((0, 1, ada), (impact["publishedRecords"]!["count"]!.GetValue<int>(), impact["archivedRecords"]!["count"]!.GetValue<int>(),
            impact["archivedRecords"]!["ids"]![0]!.GetValue<string>()));
        await admin.CorrectArchivedAsync(ada, 1, new JsonObject { ["externalId1"] = null }, "The IMDb mapping is retired with the switch.");
        Assert.Equal("archived", await HashScenario.RecordStateAsync(share, ada));
        Assert.Equal(0, await ProfileScenario.ClaimCountAsync(share, $"record_id = '{ada}'"));

        // An open reactivation request that would bring a profile value back blocks.
        var reactivation = await world.Carla.SubmitForReviewAsync(ArchiveScenario.Reactivate(ada, "person", 2, new { name = "Ada", externalId1 = "nm1" }));
        impact = await BlockedAsync();
        Assert.Equal((0, 0, 1), (impact["publishedRecords"]!["count"]!.GetValue<int>(), impact["archivedRecords"]!["count"]!.GetValue<int>(), impact["openProposals"]!["count"]!.GetValue<int>()));
        await world.Carla.WithdrawAsync(reactivation);

        // An open proposal blocks.
        var carlas = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Mary", externalId1 = "nm2" }));
        impact = await BlockedAsync();
        Assert.Equal((0, 0, 1), (impact["publishedRecords"]!["count"]!.GetValue<int>(), impact["archivedRecords"]!["count"]!.GetValue<int>(), impact["openProposals"]!["count"]!.GetValue<int>()));
        await world.Carla.WithdrawAsync(carlas);

        // The preview is clean now, but a proposal submitted before publication blocks it at commit.
        var clean = await admin.PreviewProfileAsync(1);
        Assert.Empty(ProfileScenario.Errors(clean));
        var late = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Mary", externalId1 = "nm2" }));
        var refused = await admin.FailAsync(HttpMethod.Post, $"{ProfileScenario.DraftPath}/publish",
            new { version = 1, previewToken = clean["previewToken"]!.GetValue<string>() }, HttpStatusCode.Conflict);
        Assert.Equal("profile_change_blocked", refused.Code);
        Assert.Equal(("profileId", "profile_switch_blocked"), (Assert.Single(refused.Fields!).Field, refused.Fields![0].Code));
        Assert.Equal(custom, (await world.Reader.ActiveProfileAsync())["id"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await admin.StatusAsync(HttpMethod.Get, ProfileScenario.DraftPath));

        await world.Carla.WithdrawAsync(late);
        var switched = await admin.PublishProfileDraftAsync(1);
        Assert.Equal(StandardProfile.Id, switched["id"]!.GetValue<string>());
        var capabilities = await ProfileScenario.CapabilitiesAsync(api);
        Assert.Equal(["*"], capabilities["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Null(capabilities["profileRevisions"]);

        // Cleo's private draft keeps its profile context and its values, and the preview explains the mismatch.
        var kept = await world.Cleo.GetAsync<JsonObject>($"/api/web/contributions/drafts/{cleoDraft.Id}");
        Assert.Equal(custom, kept["profileId"]!.GetValue<string>());
        Assert.Equal("Q7", kept["items"]![0]!["document"]!["externalId2"]!.GetValue<string>());
        var stale = await world.Cleo.PreviewAsync(cleoDraft);
        Assert.Equal(("profile_context_changed", "externalId2"), (Assert.Single(stale.Errors).Code, stale.Errors[0].Field));
    }

    [Fact]
    [Trait("Case", "M3-04")]
    public async Task Requirements_the_next_profile_cannot_offer_block_publication_unless_replaced_together()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        var custom = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition()))["id"]!.GetValue<string>();
        await admin.SetRequirementsAsync(new JsonObject { ["person"] = new JsonArray("genderId"), ["video"] = new JsonArray("publishedOn") });

        await admin.StartProfileDraftAsync("standard");
        var preview = await admin.PreviewProfileAsync(1);
        Assert.Null(preview["previewToken"]);
        Assert.Equal(("requirements.person", "requirement_unsupported"), Assert.Single(ProfileScenario.Errors(preview)));
        Assert.Equal("genderId", Assert.Single(preview["impact"]!["requirements"]!.AsArray())!["field"]!.GetValue<string>());

        // Replacing the requirements in the same publication applies both at once.
        var replacement = new JsonObject { ["video"] = new JsonArray("publishedOn") };
        var invalid = await admin.PreviewProfileAsync(1, new JsonObject { ["person"] = new JsonArray("genderId") });
        Assert.Equal(("requirements.person[0]", "field_not_enabled"), Assert.Single(ProfileScenario.Errors(invalid)));
        await admin.PublishProfileDraftAsync(1, replacement);
        var active = await world.Reader.ActiveProfileAsync();
        Assert.Equal(StandardProfile.Id, active["id"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(replacement, active["requirements"]));
        Assert.NotEqual(custom, active["id"]!.GetValue<string>());
    }
    [Fact]
    [Trait("Case", "M3-03")]
    public async Task The_export_of_a_custom_profile_holds_no_share_requirements_and_ignores_an_unpublished_changed_draft()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        using var api = share.NewApiClient((await admin.CreateApiKeyAsync("Profile check")).Secret);
        var id = (await admin.PublishProfileAsync(ProfileScenario.FilmDefinition(), name: "Film archive"))["id"]!.GetValue<string>();
        await admin.SetRequirementsAsync(new JsonObject { ["person"] = new JsonArray("genderId"), ["video"] = new JsonArray("studioIds") });

        // A changed definition is saved and previewed but not published: the revision stays 1.
        await admin.StartProfileDraftAsync();
        var next = ProfileScenario.FilmDefinition();
        next["codes"]!["people.genderId"]!["3"] = new JsonObject { ["meaning"] = "Nonbinary" };
        var saved = await admin.SaveProfileDraftAsync(new { version = 1, name = "Film archive (draft)", definition = next });
        var preview = await admin.PreviewProfileAsync(ProfileScenario.Version(saved));
        Assert.True(preview["definitionChanged"]!.GetValue<bool>());
        Assert.Equal(1, (await ProfileScenario.CapabilitiesAsync(api))["profileRevisions"]![id]!.GetValue<int>());

        // The export is the published revision: no requirements, nothing of the draft.
        var (status, _, file) = await world.Reader.DownloadAsync("/api/web/profile/export");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["definition", "description", "id", "name", "publisherRevision"], file!.Select(p => p.Key).Order());
        Assert.Equal((id, "Film archive", 1), (file!["id"]!.GetValue<string>(), file["name"]!.GetValue<string>(), file["publisherRevision"]!.GetValue<int>()));
        Assert.Null(file["definition"]!["codes"]!["people.genderId"]!["3"]);
        Assert.DoesNotContain("requirements", file.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("studioIds", file.ToJsonString(), StringComparison.Ordinal);
        // The share still has its requirements.
        Assert.Equal(new JsonArray("genderId").ToJsonString(), (await world.Reader.ActiveProfileAsync())["requirements"]!["person"]!.ToJsonString());
    }

    [Fact]
    [Trait("Case", "M3-04")]
    public async Task Coded_values_block_a_switch_and_open_proposals_are_rechecked_after_a_compatible_update()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var admin = world.Admin;
        await admin.PublishProfileAsync(ProfileScenario.FilmDefinition());
        await admin.EnableAutomaticApprovalAsync(hours: 24);

        // A published person with only a coded value blocks a switch back to Standard.
        var ada = (await admin.PublishDirectlyAsync(Person("new-1", new { name = "Ada", genderId = 1 })))["new-1"];
        await admin.StartProfileDraftAsync("standard");
        var blocked = await admin.PreviewProfileAsync(1);
        Assert.Null(blocked["previewToken"]);
        Assert.Equal((1, ada), (blocked["impact"]!["publishedRecords"]!["count"]!.GetValue<int>(), blocked["impact"]!["publishedRecords"]!["ids"]![0]!.GetValue<string>()));
        await MemberClient.Expect(await admin.SendAsync(HttpMethod.Delete, $"{ProfileScenario.DraftPath}?version=1"), HttpStatusCode.NoContent);

        // An open proposal assigns code 2; a compatible revision deprecates that code and rechecks the proposal.
        var pending = await world.Carla.SubmitForReviewAsync(Person("new-1", new { name = "Grace", genderId = 2 }));
        Assert.Contains("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, pending));
        var deprecated = ProfileScenario.FilmDefinition();
        deprecated["codes"]!["people.genderId"]!["2"]!["deprecated"] = true;
        await admin.PublishProfileAsync(deprecated);

        var stored = await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT status || '|' || coalesce(auto_approve_at::text, 'none') || '|' || coalesce(review_issues::text, '') FROM submissions WHERE id = '{pending}'");
        Assert.StartsWith("pending|none|", stored, StringComparison.Ordinal);
        Assert.Contains("deprecated_code", stored, StringComparison.Ordinal);
        using (var approval = await admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{pending}/approve", new { revision = 1 }))
        {
            Assert.NotEqual(HttpStatusCode.OK, approval.StatusCode);
        }
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE type = 'person'"));
    }
}
