using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Testing;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M3-15 and the report sentences of M3-12, M3-16, and M2-06: community content reports through the real web API, the
/// storage container, and PostgreSQL (decision record 0021). Members report; Moderators and Administrators decide
/// catalog reports, Administrators alone decide profile reports; a hide is enforced in every read path and survives
/// edits, restoration, merge, and reactivation until a reviewer reverses it.
/// </summary>
public sealed class M3ContentReportTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    [Fact]
    [Trait("Case", "M3-15")]
    [Trait("Case", "M3-12")]
    public async Task A_reported_cover_shared_with_another_use_is_hidden_everywhere_and_the_hide_can_be_reversed()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");

        // One byte-identical file, two uses with their own IDs.
        var bytes = TestImages.Jpeg(1200, 800);
        var first = await carla.UploadAsync(bytes);
        var second = await cleo.UploadAsync(bytes);
        var still = await carla.UploadAsync(TestImages.Jpeg(1024, 576));
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(DISTINCT file_sha256) FROM image_uses WHERE id IN ('{first.Id}', '{second.Id}')"));
        var harbor = await ImageScenario.PublishVideoWithImagesAsync(carla, admin, "Harbor at dawn", first.Id, still.Id);
        var pier = await ImageScenario.PublishVideoWithImagesAsync(cleo, admin, "Pier at dusk", second.Id);
        var key = (await rhea.CreateApiKeyAsync("Library")).Secret;

        // A Reader reports the cover. The report alone changes no visibility; repeating it updates the open report.
        var report = await rhea.ReportImageAsync(first.Id);
        Assert.Equal(("created", $"image:{first.Id}"), (report.Str("outcome"), report.Str("subjectKey")));
        var subject = report.Str("subjectKey");
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(first.Id));
        Assert.Equal(first.Id, (await rhea.RecordAsync(harbor))["coverImageId"]!.GetValue<string>());
        var repeated = await rhea.ReportAsync(new { kind = "image", imageId = first.Id, explanation = "It is still unsuitable." }, HttpStatusCode.OK);
        Assert.Equal(("updated", report.Str("id")), (repeated.Str("outcome"), repeated.Str("id")));
        await cleo.ReportImageAsync(first.Id);

        // The members who handle catalog reports hear about the subject once; the reporters do not.
        var received = Assert.Single(await mona.NoticesAsync("content_report_received"));
        Assert.Equal($"/review/content-reports/{Uri.EscapeDataString(subject)}", received.Str("link"));
        Assert.Single(await admin.NoticesAsync("content_report_received"));
        Assert.Empty(await rhea.NoticesAsync("content_report_received"));

        // Only reviewers open the queue; one subject gathers both reports.
        await rhea.FailAsync(HttpMethod.Get, ContentReportScenario.CatalogQueue, null, HttpStatusCode.Forbidden);
        await carla.FailAsync(HttpMethod.Get, ContentReportScenario.CatalogQueue, null, HttpStatusCode.Forbidden);
        await carla.FailAsync(HttpMethod.Post, $"{ContentReportScenario.CatalogQueue}/{Uri.EscapeDataString(subject)}/decide",
            new { decision = "hide", reason = "Mine." }, HttpStatusCode.Forbidden);
        var queued = Assert.Single(await mona.ReportQueueAsync());
        Assert.Equal((subject, 2, harbor), (queued.Str("subjectKey"), queued!["openReports"]!.GetValue<int>(), queued.Str("recordId")));
        var detail = await mona.SubjectAsync(subject);
        Assert.Equal(2, detail["reports"]!.AsArray().Count);
        Assert.Equal(("video", false), (detail["material"].Str("imagePurpose"), detail["material"]!["imageHidden"]!.GetValue<bool>()));
        Assert.Equal("reason", Assert.Single((await mona.FailAsync(HttpMethod.Post, $"{ContentReportScenario.CatalogQueue}/{Uri.EscapeDataString(subject)}/decide",
            new { decision = "hide" }, HttpStatusCode.UnprocessableEntity)).Fields!).Field);

        // One decision hides the use for every report.
        var decision = await mona.DecideAsync(subject, "hide", "The picture breaks the share rules.");
        Assert.Equal(("hidden", 2, "mona", true), (decision.Str("outcome"), decision["reports"]!.GetValue<int>(), decision["decidedBy"].Str("username"), decision["active"]!.GetValue<bool>()));
        foreach (var member in new[] { rhea, carla, cleo })
        {
            Assert.Equal(HttpStatusCode.NotFound, await member.ImageStatusAsync(first.Id));
            Assert.Equal(HttpStatusCode.NotFound, await member.ImageStatusAsync(first.Id, thumbnail: true));
            Assert.Equal(HttpStatusCode.OK, await member.ImageStatusAsync(second.Id));
            Assert.Equal(HttpStatusCode.OK, await member.ImageStatusAsync(still.Id));
        }
        // Hiding the cover keeps the video and the rest of the gallery.
        var visible = await rhea.RecordAsync(harbor);
        Assert.Equal(("Harbor at dawn", null), (visible.Str("title"), visible["coverImageId"]?.GetValue<string>()));
        Assert.Equal([still.Id], visible["imageIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        Assert.Equal(second.Id, (await rhea.RecordAsync(pier))["coverImageId"]!.GetValue<string>());
        using (var api = share.NewApiClient(key))
        {
            var page = await SourceApi.CatalogAsync(api, new { collection = "videos", limit = 100 });
            Assert.Equal(2, page.Items.Count);
            Assert.DoesNotContain(first.Id, string.Join("", page.Items.Select(i => i.ToJsonString())), StringComparison.Ordinal);
        }
        // Authorized reviewers still inspect the material.
        Assert.Equal(HttpStatusCode.OK, await mona.ImageStatusAsync(first.Id));
        var inspected = await mona.GetAsync<JsonObject>($"/api/web/review/content/records/{harbor}");
        Assert.Equal([first.Id], inspected["hiddenImageIds"]!.AsArray().Select(i => i!.GetValue<string>()));
        await rhea.FailAsync(HttpMethod.Get, $"/api/web/review/content/records/{harbor}", null, HttpStatusCode.Forbidden);

        // Each reporter hears the outcome of their own report and sees the reviewer's reason.
        foreach (var reporter in new[] { rhea, cleo })
        {
            var decided = Assert.Single(await reporter.NoticesAsync("content_report_decided"));
            var own = Assert.Single(await reporter.OwnReportsAsync());
            Assert.Equal($"/contributions/content-reports/{own.Str("id")}", decided.Str("link"));
            Assert.Equal(("hidden", "The picture breaks the share rules."), (own.Str("status"), own.Str("decisionReason")));
        }
        Assert.Empty(await mona.ReportQueueAsync());

        // Duplicate previews do not reveal the hidden cover.
        var duplicate = await cleo.CreateDraftAsync(CatalogScenario.NewVideo("Harbor at dawn"));
        using (var preview = await cleo.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{duplicate.Id}/preview", new { version = duplicate.Version }))
        {
            var text = await preview.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("duplicate", text, StringComparison.Ordinal);
            Assert.DoesNotContain(first.Id, text, StringComparison.Ordinal);
        }

        // An edit drops the cover; restoring the revision that showed it is blocked while it stays hidden.
        await admin.PublishDirectlyAsync(M2Scenario.Edit(harbor, "video", 1, new { title = "Harbor at dawn", imageIds = new[] { still.Id } }));
        var blocked = await mona.PostAsync<JsonObject>($"/api/web/records/{harbor}/history/1/restore/preview", new { });
        Assert.Null(blocked["previewToken"]);
        Assert.Contains(blocked["obstacles"]!.AsArray(), o => o.Str("code") == "image_hidden");
        Assert.DoesNotContain(first.Id, (await rhea.GetAsync<JsonObject>($"/api/web/records/{harbor}/history")).ToJsonString(), StringComparison.Ordinal);

        // The decision is kept for authorized reviewers, who reverse it: the old URL works again and restoration is possible.
        var history = (await mona.GetAsync<JsonObject>($"/api/web/review/content-decisions?recordId={harbor}"))["items"]!.AsArray();
        Assert.Equal(decision.Str("id"), Assert.Single(history).Str("id"));
        await rhea.FailAsync(HttpMethod.Post, $"/api/web/review/content-decisions/{decision.Str("id")}/reverse", new { reason = "No." }, HttpStatusCode.Forbidden);
        var reversed = await mona.ReverseAsync(decision, "The picture was mistaken for another one.");
        Assert.Equal((false, "mona", "The picture was mistaken for another one."),
            (reversed["active"]!.GetValue<bool>(), reversed["reversedBy"].Str("username"), reversed.Str("reversalReason")));
        Assert.Equal("already_reversed", (await mona.FailAsync(HttpMethod.Post, $"/api/web/review/content-decisions/{decision.Str("id")}/reverse",
            new { reason = "Again." }, HttpStatusCode.Conflict)).Code);
        var restorable = await mona.PostAsync<JsonObject>($"/api/web/records/{harbor}/history/1/restore/preview", new { });
        Assert.Empty(restorable["obstacles"]!.AsArray());
        var restored = await M2Scenario.ReadCreatedAsync<SubmitResultDto>(await mona.SendAsync(HttpMethod.Post, $"/api/web/records/{harbor}/history/1/restore",
            new { currentRevision = 2, previewToken = restorable.Str("previewToken") }));
        Assert.Equal("published", restored.Outcome);
        Assert.Equal(first.Id, (await rhea.RecordAsync(harbor))["coverImageId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(first.Id));
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(first.Id, thumbnail: true));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action = 'content.hidden'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM audit_log WHERE action = 'content.restriction_reversed'"));
        Assert.Equal(2L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM image_files"));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Dismissed_reports_change_nothing_and_only_administrators_decide_profile_reports()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage);
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var mona = await share.AddModeratorAsync(admin, "mona");
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var video = await CatalogScenario.PublishVideoAsync(carla, admin, "Lantern festival", new { description = "Paper lanterns over the river." });

        // Dismissal: the content stays, the reporter learns the reason, and the decision cannot be reversed.
        var report = await rhea.ReportFieldAsync(video, "description");
        Assert.Equal($"field:{video}:description", report.Str("subjectKey"));
        var dismissed = await mona.DecideAsync(report.Str("subjectKey"), "dismiss", "The description is accurate.");
        Assert.Equal(("dismissed", false), (dismissed.Str("outcome"), dismissed["active"]!.GetValue<bool>()));
        Assert.Equal("Paper lanterns over the river.", (await rhea.RecordAsync(video)).Str("description"));
        var own = Assert.Single(await rhea.OwnReportsAsync());
        Assert.Equal(("dismissed", "The description is accurate."), (own.Str("status"), own.Str("decisionReason")));
        Assert.Equal("not_reversible", (await mona.FailAsync(HttpMethod.Post, $"/api/web/review/content-decisions/{dismissed.Str("id")}/reverse",
            new { reason = "Changed my mind." }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("no_open_reports", (await mona.FailAsync(HttpMethod.Post,
            $"{ContentReportScenario.CatalogQueue}/{Uri.EscapeDataString(report.Str("subjectKey"))}/decide",
            new { decision = "hide", reason = "Second thoughts." }, HttpStatusCode.Conflict)).Code);
        // A dismissed report can be filed again as a new report.
        Assert.Equal("created", (await rhea.ReportFieldAsync(video, "description", "The description names a private person.")).Str("outcome"));

        // Invalid reports name the problem; nobody reports their own profile or a member who does not exist.
        Assert.Equal("explanation", Assert.Single((await rhea.FailAsync(HttpMethod.Post, ContentReportScenario.Reports,
            new { kind = "record", recordId = video, explanation = " " }, HttpStatusCode.UnprocessableEntity)).Fields!).Field);
        Assert.Equal("own_profile", Assert.Single((await rhea.FailAsync(HttpMethod.Post, ContentReportScenario.Reports,
            new { kind = "profile", username = "rhea", explanation = "Testing." }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);
        Assert.Equal("subject_not_found", (await rhea.FailAsync(HttpMethod.Post, ContentReportScenario.Reports,
            new { kind = "profile", username = "nobody", explanation = "Testing." }, HttpStatusCode.NotFound)).Code);
        Assert.Equal("subject_not_found", (await rhea.FailAsync(HttpMethod.Post, ContentReportScenario.Reports,
            new { kind = "record", recordId = "v_missing", explanation = "Testing." }, HttpStatusCode.NotFound)).Code);

        // A profile report: routed to Administrators only, enforced on the server.
        using (var picture = await carla.SendImageAsync(HttpMethod.Put, "/api/web/account/picture", TestImages.Jpeg(600, 600)))
        {
            await MemberClient.Expect(picture, HttpStatusCode.OK);
        }
        var pictureId = (await carla.GetAsync<ProfilePictureDto>("/api/web/account/picture")).ImageId!;
        using (var named = await carla.SendAsync(HttpMethod.Put, "/api/web/account/display-name", new { displayName = "Carla the Rude" }))
        {
            await MemberClient.Expect(named, HttpStatusCode.OK);
        }
        var profileReport = await rhea.ReportProfileAsync("carla");
        var profileKey = profileReport.Str("subjectKey");
        Assert.StartsWith("profile:", profileKey, StringComparison.Ordinal);
        var profileNotice = Assert.Single(await admin.NoticesAsync("profile_report_received"));
        Assert.Equal($"/admin/profile-reports/{Uri.EscapeDataString(profileKey)}", profileNotice.Str("link"));
        Assert.Empty(await mona.NoticesAsync("profile_report_received"));
        Assert.DoesNotContain(await mona.ReportQueueAsync(), s => s.Str("kind") == "profile");
        await mona.FailAsync(HttpMethod.Get, ContentReportScenario.ProfileQueue, null, HttpStatusCode.Forbidden);
        await mona.FailAsync(HttpMethod.Get, $"{ContentReportScenario.ProfileQueue}/{Uri.EscapeDataString(profileKey)}", null, HttpStatusCode.Forbidden);
        await mona.FailAsync(HttpMethod.Get, $"{ContentReportScenario.CatalogQueue}/{Uri.EscapeDataString(profileKey)}", null, HttpStatusCode.Forbidden);
        await mona.FailAsync(HttpMethod.Post, $"{ContentReportScenario.ProfileQueue}/{Uri.EscapeDataString(profileKey)}/decide",
            new { decision = "hide", reason = "Offensive." }, HttpStatusCode.Forbidden);
        await mona.FailAsync(HttpMethod.Post, $"{ContentReportScenario.CatalogQueue}/{Uri.EscapeDataString(profileKey)}/decide",
            new { decision = "hide", reason = "Offensive." }, HttpStatusCode.Forbidden);
        await mona.FailAsync(HttpMethod.Get, "/api/web/admin/profile-decisions", null, HttpStatusCode.Forbidden);

        var profileQueue = Assert.Single(await admin.ReportQueueAsync(profiles: true));
        Assert.Equal(("carla", 1), (profileQueue.Str("username"), profileQueue!["openReports"]!.GetValue<int>()));
        Assert.Equal("Carla the Rude", (await admin.SubjectAsync(profileKey))["material"].Str("displayName"));
        var hidden = await admin.DecideAsync(profileKey, "hide", "The display name insults other members.");
        Assert.Equal("hidden", hidden.Str("outcome"));

        // The restriction hides the name and picture but changes neither role nor sign-in status.
        Assert.Equal(HttpStatusCode.NotFound, await rhea.ImageStatusAsync(pictureId));
        await carla.SignOutAsync();
        var session = await carla.SignInAsync("carla");
        Assert.Equal("contributor", session.Member.Role);
        Assert.Equal("content_restricted", Assert.Single((await carla.FailAsync(HttpMethod.Put, "/api/web/account/display-name",
            new { displayName = "Carla the Rude" }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);
        using (var renamed = await carla.SendAsync(HttpMethod.Put, "/api/web/account/display-name", new { displayName = "Carla" }))
        {
            await MemberClient.Expect(renamed, HttpStatusCode.OK);
        }
        Assert.Equal("contributor", await DatabaseSnapshot.ScalarAsync<string>(share.Database, "SELECT role FROM members WHERE username = 'carla'"));
        Assert.Equal(2, (await rhea.NoticesAsync("content_report_decided")).Count);

        // Administrators review and reverse the profile restriction.
        var profileDecisions = (await admin.GetAsync<JsonObject>("/api/web/admin/profile-decisions?username=carla&activeOnly=true"))["items"]!.AsArray();
        Assert.Equal(hidden.Str("id"), Assert.Single(profileDecisions).Str("id"));
        await mona.FailAsync(HttpMethod.Post, $"/api/web/admin/profile-decisions/{hidden.Str("id")}/reverse", new { reason = "No." }, HttpStatusCode.Forbidden);
        await mona.FailAsync(HttpMethod.Post, $"/api/web/review/content-decisions/{hidden.Str("id")}/reverse", new { reason = "No." }, HttpStatusCode.Forbidden);
        await admin.ReverseAsync(hidden, "The name was a quotation.");
        Assert.Equal(HttpStatusCode.OK, await rhea.ImageStatusAsync(pictureId));
        using (var back = await carla.SendAsync(HttpMethod.Put, "/api/web/account/display-name", new { displayName = "Carla the Rude" }))
        {
            await MemberClient.Expect(back, HttpStatusCode.OK);
        }
    }

    [Fact]
    [Trait("Case", "M3-15")]
    [Trait("Case", "M3-12")]
    [Trait("Case", "M3-16")]
    public async Task A_hidden_field_survives_edits_restoration_merge_and_reactivation_and_cannot_be_reintroduced()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, carla, cleo, rhea) = (world.Admin, world.Carla, world.Cleo, world.Reader);
        var mona = await share.AddModeratorAsync(admin, "mona");
        const string Abuse = "Quillwort insults about a named neighbour";
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Night ferry", description = Abuse, alternativeTitles = new[] { "Quillwort ferry" } }),
            M2Scenario.Create("b", "video", new { title = "Night ferry crossing" }));
        var (ferry, crossing) = (ids["a"], ids["b"]);

        await rhea.ReportFieldAsync(ferry, "description");
        var altReport = await cleo.ReportFieldAsync(ferry, "alternativeTitles", "One alternative title is a slur.");
        var decision = await mona.DecideAsync($"field:{ferry}:description", "hide", "Insults a private person.");
        Assert.Equal([new JsonObject { ["scope"] = "field", ["recordId"] = ferry, ["field"] = "description", ["active"] = true }.ToJsonString()],
            decision["restrictions"]!.AsArray().Select(r => r!.ToJsonString()));
        Assert.Null((await rhea.RecordAsync(ferry))["description"]);
        Assert.Equal("Night ferry", (await rhea.RecordAsync(ferry)).Str("title"));
        // Members who can edit learn which field is restricted, never its content; Readers are not told.
        var editorView = await carla.GetAsync<JsonObject>($"/api/web/records/{ferry}");
        Assert.Equal(["description"], editorView["restrictedFields"]!.AsArray().Select(f => f!.GetValue<string>()));
        Assert.DoesNotContain("Quillwort insults", editorView.ToJsonString(), StringComparison.Ordinal);
        Assert.Null((await rhea.GetAsync<JsonObject>($"/api/web/records/{ferry}"))["restrictedFields"]);
        Assert.Null((await carla.GetAsync<JsonObject>($"/api/web/records/{crossing}"))["restrictedFields"]);

        // An edit from the visible document keeps the hidden value stored and hidden; nobody sees it in comparisons.
        var visible = await carla.RecordAsync(ferry);
        visible["recordedOn"] = "2020-05-01";
        var edit = await carla.CreateDraftAsync(M2Scenario.Edit(ferry, "video", 1, visible));
        var editPreview = await carla.PreviewAsync(edit);
        Assert.Empty(editPreview.Errors);
        Assert.DoesNotContain("Quillwort insults", System.Text.Json.JsonSerializer.Serialize(editPreview, MemberClient.Json), StringComparison.Ordinal);
        await admin.ApproveAsync((await carla.PreviewAndSubmitAsync(edit)).SubmissionId!.Value, 1);
        Assert.Equal(Abuse, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document->>'description' FROM records WHERE id = '{ferry}'"));
        Assert.Null((await rhea.RecordAsync(ferry))["description"]);

        // A new value replaces the hidden one; a proposal cannot bring the hidden value back, and a restoration cannot either.
        var replaced = await admin.RecordAsync(ferry);
        replaced["description"] = "A calm crossing at night.";
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ferry, "video", 2, replaced));
        Assert.Equal("A calm crossing at night.", (await rhea.RecordAsync(ferry)).Str("description"));
        var current = await cleo.RecordAsync(ferry);
        current["description"] = Abuse;
        var reintroduced = await cleo.PreviewAsync(await cleo.CreateDraftAsync(M2Scenario.Edit(ferry, "video", 3, current)));
        Assert.Contains(reintroduced.Errors, e => e.Code == "content_restricted" && e.Field == "description");
        var blocked = await mona.PostAsync<JsonObject>($"/api/web/records/{ferry}/history/1/restore/preview", new { });
        Assert.Contains(blocked["obstacles"]!.AsArray(), o => o.Str("code") == "content_hidden" && o.Str("field") == "description");

        // A hidden list item stays stored and hidden when an edit adds another item next to it.
        await mona.DecideAsync(altReport.Str("subjectKey"), "hide", "The alternative title is a slur.");
        Assert.Null((await rhea.RecordAsync(ferry))["alternativeTitles"]);
        var titled = await admin.RecordAsync(ferry);
        titled["alternativeTitles"] = new JsonArray("Ferry by night");
        await admin.PublishDirectlyAsync(M2Scenario.Edit(ferry, "video", 3, titled));
        Assert.Equal(["Ferry by night"], (await rhea.RecordAsync(ferry))["alternativeTitles"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal(2, await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT jsonb_array_length(document->'alternativeTitles') FROM records WHERE id = '{ferry}'"));
        // The slur also no longer finds the record.
        Assert.DoesNotContain(ferry, (await rhea.GetAsync<JsonObject>("/api/web/catalog/videos?q=Quillwort")).ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(ferry, (await rhea.GetAsync<JsonObject>("/api/web/catalog/videos?q=Ferry%20by%20night")).ToJsonString(), StringComparison.Ordinal);

        // A merge carries the restriction to the survivor, with the open report.
        var pending = await rhea.ReportRecordAsync(ferry, "This record duplicates another.");
        var preview = await mona.PostAsync<JsonObject>("/api/web/review/merges/preview", new { survivorId = crossing, retiredId = ferry });
        var merged = await M2Scenario.ReadCreatedAsync<JsonObject>(await mona.SendAsync(HttpMethod.Post, "/api/web/review/merges", new
        {
            survivorId = crossing,
            retiredId = ferry,
            reason = "Both records describe the same work.",
            previewToken = preview.Str("previewToken"),
        }));
        Assert.NotNull(merged);
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_restrictions WHERE record_id = '{ferry}' AND lifted_at IS NULL"));
        Assert.Equal(2L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_restrictions WHERE record_id = '{crossing}' AND lifted_at IS NULL"));
        Assert.Equal($"record:{crossing}", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
            $"SELECT subject_key FROM content_reports WHERE id = '{pending.Str("id")}'"));
        var survivor = await rhea.RecordAsync(crossing);
        Assert.DoesNotContain("Quillwort", survivor.ToJsonString(), StringComparison.Ordinal);
        var survivorDocument = await admin.RecordAsync(crossing);
        survivorDocument["description"] = Abuse;
        var survivorEdit = await admin.PreviewAsync(await admin.CreateDraftAsync(M2Scenario.Edit(crossing, "video",
            (await admin.GetAsync<RecordDetailDto>($"/api/web/records/{crossing}")).Revision, survivorDocument)));
        Assert.Contains(survivorEdit.Errors, e => e.Code == "content_restricted" && e.Field == "description");

        // Archival and reactivation keep the restriction.
        await mona.ArchiveAsync(crossing, "Archived for the test.");
        await mona.ReactivateAsync(crossing);
        Assert.DoesNotContain("Quillwort", (await rhea.RecordAsync(crossing)).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(2L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_restrictions WHERE record_id = '{crossing}' AND lifted_at IS NULL"));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task A_record_withheld_for_its_hidden_title_disappears_from_search_links_and_duplicate_checks()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, carla, cleo, rhea) = (world.Admin, world.Carla, world.Cleo, world.Reader);
        var ids = await admin.PublishDirectlyAsync(
            M2Scenario.Create("s", "studio", new { name = "Mooncrest Slurs Inc" }),
            M2Scenario.Create("v", "video", new { title = "Lighthouse keeper", studioIds = new[] { "s" } }));
        var (studio, video) = (ids["s"], ids["v"]);

        var report = await rhea.ReportFieldAsync(studio, "name", "The studio name is a slur.");
        // My reports names the record from what members see: the title now, nothing once the name is hidden.
        var videoReport = await rhea.ReportAsync(new { kind = "record", recordId = video, explanation = "Wrong studio." }, HttpStatusCode.Created);
        async Task<(string? Type, string? Title)> OwnTitleAsync(string id)
        {
            var own = (await rhea.OwnReportsAsync()).Single(r => r.Str("id") == id)!;
            return (own["recordType"]?.GetValue<string>(), own["recordTitle"]?.GetValue<string>());
        }
        Assert.Equal(("studio", "Mooncrest Slurs Inc"), await OwnTitleAsync(report.Str("id")));
        await admin.DecideAsync(report.Str("subjectKey"), "hide", "The name is a slur.");
        Assert.Equal((null, null), await OwnTitleAsync(report.Str("id")));
        Assert.Equal(("video", "Lighthouse keeper"), await OwnTitleAsync(videoReport.Str("id")));
        Assert.DoesNotContain("Mooncrest", (await rhea.GetAsync<JsonObject>(ContentReportScenario.Reports)).ToJsonString(), StringComparison.Ordinal);

        // The record cannot be shown without its name, so members do not get it at all; the linked video stays usable.
        await rhea.FailAsync(HttpMethod.Get, $"/api/web/records/{studio}", null, HttpStatusCode.NotFound);
        var linked = await rhea.RecordAsync(video);
        Assert.Equal("Lighthouse keeper", linked.Str("title"));
        Assert.DoesNotContain(studio, linked.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(studio, (await rhea.GetAsync<JsonObject>("/api/web/catalog/studios")).ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(studio, (await cleo.GetAsync<JsonObject>("/api/web/records/search?type=studio&q=Mooncrest")).ToJsonString(), StringComparison.Ordinal);
        await rhea.FailAsync(HttpMethod.Post, ContentReportScenario.Reports, new { kind = "record", recordId = studio, explanation = "Again." }, HttpStatusCode.NotFound);

        // A duplicate check of the same name does not reveal the withheld record.
        var draft = await cleo.CreateDraftAsync(M2Scenario.Create("n", "studio", new { name = "Mooncrest Slurs Inc" }));
        using (var preview = await cleo.SendAsync(HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/preview", new { version = draft.Version }))
        {
            Assert.DoesNotContain(studio, await preview.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }

        // A new link to the withheld record is refused; an edit of the video keeps the link it cannot see.
        var linking = await cleo.PreviewAsync(await cleo.CreateDraftAsync(M2Scenario.Create("l", "video", new { title = "Second keeper", studioIds = new[] { studio } })));
        Assert.NotEmpty(linking.Errors);
        Assert.DoesNotContain("Mooncrest", System.Text.Json.JsonSerializer.Serialize(linking, MemberClient.Json), StringComparison.Ordinal);
        var edit = await carla.RecordAsync(video);
        edit["description"] = "A keeper and his lamp.";
        await admin.ApproveAsync(await carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 1, edit)), 1);
        Assert.Equal(studio, await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT document->'studioIds'->>0 FROM records WHERE id = '{video}'"));

        // Reviewers inspect the record and reverse the decision; the studio returns everywhere.
        var inspected = await admin.GetAsync<JsonObject>($"/api/web/review/content/records/{studio}");
        Assert.True(inspected["withheld"]!.GetValue<bool>());
        Assert.Equal("Mooncrest Slurs Inc", inspected["document"].Str("name"));
        var decision = Assert.Single((await admin.GetAsync<JsonObject>($"/api/web/review/content-decisions?recordId={studio}&activeOnly=true"))["items"]!.AsArray());
        await admin.ReverseAsync(decision!.AsObject());
        Assert.Equal("Mooncrest Slurs Inc", (await rhea.RecordAsync(studio)).Str("name"));
        Assert.Equal(("studio", "Mooncrest Slurs Inc"), await OwnTitleAsync(report.Str("id")));
        Assert.Equal([studio], (await rhea.RecordAsync(video))["studioIds"]!.AsArray().Select(s => s!.GetValue<string>()));
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Two_reviewers_deciding_the_same_reports_at_once_record_exactly_one_decision()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, carla, rhea) = (world.Admin, world.Carla, world.Reader);
        var mona = await share.AddModeratorAsync(admin, "mona");
        var milo = await share.AddModeratorAsync(admin, "milo");

        foreach (var (title, round) in new[] { "Amber quarry", "Basalt meadow", "Cobalt orchard", "Dune lighthouse" }.Select((t, i) => (t, i)))
        {
            var video = await CatalogScenario.PublishVideoAsync(carla, admin, title, new { description = $"Rude text {round}" });
            var subject = (await rhea.ReportFieldAsync(video, "description")).Str("subjectKey");
            // One hides while the other dismisses: exactly one wins, the other learns that the reports are decided.
            var start = new TaskCompletionSource();
            var hide = Task.Run(async () => { await start.Task; return await mona.TryDecideAsync(subject, "hide", "Rude."); }, TestContext.Current.CancellationToken);
            var dismiss = Task.Run(async () => { await start.Task; return await milo.TryDecideAsync(subject, "dismiss", "Fine."); }, TestContext.Current.CancellationToken);
            start.SetResult();
            using var first = await hide;
            using var second = await dismiss;
            var statuses = new[] { first.StatusCode, second.StatusCode }.Order().ToArray();
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], statuses);
            var loser = first.StatusCode == HttpStatusCode.Conflict ? first : second;
            Assert.Equal("no_open_reports", (await MemberClient.ReadError(loser, HttpStatusCode.Conflict)).Code);
            Assert.Equal(1L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_decisions WHERE subject_key = '{subject}'"));
            var hidden = first.StatusCode == HttpStatusCode.OK;
            Assert.Equal(hidden ? 1L : 0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_restrictions WHERE record_id = '{video}'"));
            Assert.Equal(hidden, (await rhea.RecordAsync(video))["description"] is null);
            Assert.Equal(hidden ? "hidden" : "dismissed", await DatabaseSnapshot.ScalarAsync<string>(share.Database,
                $"SELECT status FROM content_reports WHERE subject_key = '{subject}'"));
        }
    }

    [Fact]
    [Trait("Case", "M3-15")]
    [Trait("Case", "M3-12")]
    public async Task A_hide_racing_a_publication_that_reintroduces_the_reported_value_never_leaves_it_visible()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, carla, cleo, rhea) = (world.Admin, world.Carla, world.Cleo, world.Reader);
        var mona = await share.AddModeratorAsync(admin, "mona");
        var outcomes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (title, round) in new[] { "Elm canal", "Fjord tram", "Granite bridge", "Heron marsh", "Ivory tower", "Juniper pass" }.Select((t, i) => (t, i)))
        {
            var reported = $"Insulting text number {round}";
            var video = await CatalogScenario.PublishVideoAsync(carla, admin, title, new { description = reported });
            var subject = (await rhea.ReportFieldAsync(video, "description")).Str("subjectKey");
            // The field changes, then a pending edit puts the reported value back.
            var calm = await admin.RecordAsync(video);
            calm["description"] = "Calm text.";
            await admin.PublishDirectlyAsync(M2Scenario.Edit(video, "video", 1, calm));
            var back = await cleo.RecordAsync(video);
            back["description"] = reported;
            var submission = await cleo.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 2, back));

            var start = new TaskCompletionSource();
            var decide = Task.Run(async () => { await start.Task; return await mona.TryDecideAsync(subject, "hide", "Insults a person."); }, TestContext.Current.CancellationToken);
            var approve = Task.Run(async () =>
            {
                await start.Task;
                return await admin.SendAsync(HttpMethod.Post, $"/api/web/review/submissions/{submission}/approve", new { revision = 1 });
            }, TestContext.Current.CancellationToken);
            start.SetResult();
            using var decided = await decide;
            using var approved = await approve;

            // The hide always succeeds; the publication either committed first and is now hidden, or was refused.
            await MemberClient.Expect(decided, HttpStatusCode.OK);
            var revision = await DatabaseSnapshot.ScalarAsync<int>(share.Database, $"SELECT revision FROM records WHERE id = '{video}'");
            if (approved.IsSuccessStatusCode)
            {
                Assert.Equal(3, revision);
                outcomes.Add("published-then-hidden");
            }
            else
            {
                Assert.Equal(2, revision);
                outcomes.Add("refused");
            }
            var seen = await rhea.RecordAsync(video);
            Assert.DoesNotContain("Insulting", seen.ToJsonString(), StringComparison.Ordinal);
            // The value published in between was not reported and stays visible.
            if (revision == 2)
            {
                Assert.Equal("Calm text.", seen.Str("description"));
            }
        }
        Assert.NotEmpty(outcomes);
    }

    [Fact]
    [Trait("Case", "M3-15")]
    public async Task Reports_are_limited_per_member_and_follow_the_reporter_and_the_reported_member_through_their_lifecycle()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var (admin, carla, cleo, rhea) = (world.Admin, world.Carla, world.Cleo, world.Reader);
        await admin.SetSettingAsync("accounts.deletion_grace_days", 0);

        // Flooding is limited per member; updating an open report does not count.
        var video = await CatalogScenario.PublishVideoAsync(carla, admin, "Torrent of reports", new { description = "Text." });
        var others = new List<string>();
        for (var batch = 0; batch < 4; batch++)
        {
            var published = await admin.PublishDirectlyAsync([.. Enumerable.Range(0, 5).Select(i => M2Scenario.Create($"f{i}", "video", new { title = $"Flood {batch}-{i}" }, explanation: "A separate test record."))]);
            others.AddRange(published.Values);
        }
        foreach (var id in others.Take(19))
        {
            await cleo.ReportRecordAsync(id);
        }
        var last = await cleo.ReportRecordAsync(video);
        await cleo.ReportAsync(new { kind = "record", recordId = video, explanation = "Updated." }, HttpStatusCode.OK);
        using (var limited = await cleo.TryReportAsync(new { kind = "field", recordId = video, field = "description", explanation = "One more." }))
        {
            Assert.Equal("too_many_reports", (await MemberClient.ReadError(limited, HttpStatusCode.TooManyRequests)).Code);
            Assert.NotNull(limited.Headers.RetryAfter);
        }
        share.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal("created", (await cleo.ReportFieldAsync(video, "description")).Str("outcome"));

        // Demotion leaves reports in place; a deleted reporter's reports stay anonymously.
        await rhea.ReportRecordAsync(video);
        await admin.ChangeRoleAsync(cleo.Id(), "reader");
        Assert.Equal(21L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_reports WHERE reporter_id = '{cleo.Id()}'"));
        var cleoId = cleo.Id();
        await cleo.RequestDeletionAsync();
        await share.RunDueActionsAsync();
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM content_reports WHERE reporter_id = '{cleoId}'"));
        Assert.Equal(21L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM content_reports WHERE reporter_id IS NULL AND status = 'open'"));
        var detail = await admin.SubjectAsync(last.Str("subjectKey"));
        Assert.Equal(["Deleted User", "rhea"], detail["reports"]!.AsArray().Select(r => r!["reporter"].Str("username")).Order(StringComparer.Ordinal));

        // Reports about a deleted member's profile close, and the reporter hears why.
        var profile = await rhea.ReportProfileAsync("carla");
        await carla.RequestDeletionAsync();
        await share.RunDueActionsAsync();
        Assert.Equal(("closed", "member_deleted"), (await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM content_reports WHERE id = '{profile.Str("id")}'"),
            await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM content_reports WHERE id = '{profile.Str("id")}'")));
        Assert.Single(await rhea.NoticesAsync("content_report_closed"));
        Assert.Empty(await admin.ReportQueueAsync(profiles: true));
        // The published work of the deleted member stays reportable.
        Assert.Equal("created", (await rhea.ReportFieldAsync(video, "description")).Str("outcome"));
    }
}
