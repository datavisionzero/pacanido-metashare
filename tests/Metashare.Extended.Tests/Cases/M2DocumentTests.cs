using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-05: two document revisions with different acknowledgment requirements. The strictest pending restriction wins,
/// read-only keeps source reads, full restriction blocks the APIs, writes stay blocked until acknowledgment, and access
/// returns after each acknowledgment without new keys.
/// </summary>
public sealed class M2DocumentTests(PostgresFixture postgres)
{
    private const string Rules = "community_rules";
    private const string Privacy = "privacy_policy";

    private static async Task<HttpStatusCode> SourceReadAsync(HttpClient api)
    {
        using var response = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(api, "v1/catalog", new { collection = "videos", limit = 1 });
        return response.StatusCode;
    }

    private static async Task<(HttpStatusCode Status, string? Code)> SaveDraftAsync(MemberClient member, string title)
    {
        using var response = await member.SendAsync(HttpMethod.Post, "/api/web/contributions/drafts", new { items = new[] { CatalogScenario.NewVideo(title) } });
        var code = response.IsSuccessStatusCode ? null : (await MemberClient.ReadError(response, response.StatusCode)).Code;
        return (response.StatusCode, code);
    }

    [Fact]
    [Trait("Case", "M2-05")]
    public async Task The_strictest_pending_restriction_wins_until_each_revision_is_acknowledged()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var cora = await share.AddMemberAsync(admin, "contributor", "cora");
        var key = await cora.CreateApiKeyAsync("Library");
        using var api = share.NewApiClient(key.Secret);
        Assert.Equal(HttpStatusCode.Created, (await SaveDraftAsync(cora, "Before the rules")).Status);
        share.Clock.Advance(TimeSpan.FromMinutes(1));

        // Revision 1 of the rules asks for a read-only acknowledgment.
        var rules = await admin.PublishDocumentAsync(Rules, "# Rules\n\nBe kind.", "read_only");
        Assert.Equal((1, "read_only", 1), (rules.Revision, rules.Acknowledgment, rules.MembersAsked));
        // The request arrives in the member's real notification center, not in the Administrator's.
        var request = Assert.Single(await cora.NoticesAsync("document_acknowledgment_required"));
        Assert.Equal((Rules, "/documents/community_rules", 1, "read_only"), (request["subjectId"]!.GetValue<string>(), request["link"]!.GetValue<string>(),
            request["data"]!["revision"]!.GetValue<int>(), request["data"]!["restriction"]!.GetValue<string>()));
        Assert.Empty(await admin.NoticesAsync("document_acknowledgment_required"));

        var readOnly = await cora.BootstrapAsync();
        Assert.Equal("read_only", readOnly.Access!.Restriction);
        Assert.Null(readOnly.Access.LimitedTo);
        Assert.Equal(HttpStatusCode.OK, (await cora.Http.GetAsync("/api/web/catalog/videos")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await SourceReadAsync(api));
        Assert.Equal((HttpStatusCode.Forbidden, "acknowledgment_required"), await SaveDraftAsync(cora, "Blocked by the rules"));

        // Revision 1 of the privacy policy asks for full restriction, which is stricter and wins.
        await admin.PublishDocumentAsync(Privacy, "# Privacy\n\nWe store little.", "full");
        var full = await cora.BootstrapAsync();
        Assert.Equal("full", full.Access!.Restriction);
        Assert.Equal("acknowledgment_required", full.Access.LimitedTo);
        Assert.Equal([Rules, Privacy], full.Access.PendingAcknowledgments.Select(p => p.Kind).Order(StringComparer.Ordinal));
        Assert.Equal("acknowledgment_required", (await cora.FailAsync(HttpMethod.Get, "/api/web/catalog/videos", null, HttpStatusCode.Forbidden)).Code);
        Assert.Equal(HttpStatusCode.Forbidden, await SourceReadAsync(api));
        Assert.Equal((HttpStatusCode.Forbidden, "acknowledgment_required"), await SaveDraftAsync(cora, "Blocked by privacy"));

        // The member can still sign in, read the required documents, and acknowledge them.
        await cora.SignOutAsync();
        await cora.SignInAsync("cora");
        var documents = await cora.GetAsync<DocumentListDto>("/api/web/documents");
        Assert.Equal("full", documents.Items.Single(d => d.Kind == Privacy).PendingRestriction);
        var privacy = await cora.GetAsync<DocumentDto>($"/api/web/documents/{Privacy}");
        Assert.Contains("We store little.", privacy.Body, StringComparison.Ordinal);
        var afterPrivacy = await cora.AcknowledgeAsync(Privacy, privacy.Revision);
        Assert.Equal("read_only", afterPrivacy.Restriction);

        // Access returns at once and the same key reads again; writes stay blocked by the remaining request.
        Assert.Equal(HttpStatusCode.OK, (await cora.Http.GetAsync("/api/web/catalog/videos")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await SourceReadAsync(api));
        Assert.Equal((HttpStatusCode.Forbidden, "acknowledgment_required"), await SaveDraftAsync(cora, "Still blocked"));

        // A spelling fix asks for nothing. An outdated revision cannot be acknowledged; the current one satisfies the
        // earlier request.
        await admin.PublishDocumentAsync(Rules, "# Rules\n\nBe kind, always.");
        var outdated = await cora.FailAsync(HttpMethod.Post, $"/api/web/documents/{Rules}/acknowledgment", new { revision = 1 }, HttpStatusCode.Conflict);
        Assert.Equal("revision_outdated", outdated.Code);
        Assert.Equal("none", (await cora.AcknowledgeAsync(Rules, 2)).Restriction);
        Assert.Equal(HttpStatusCode.Created, (await SaveDraftAsync(cora, "After acknowledging")).Status);

        // A new request needs a new acknowledgment: the earlier one does not satisfy it.
        await admin.PublishDocumentAsync(Rules, "# Rules\n\nArtwork must be your own.", "read_only");
        Assert.Equal((HttpStatusCode.Forbidden, "acknowledgment_required"), await SaveDraftAsync(cora, "Blocked again"));
        Assert.Equal("read_only", (await cora.BootstrapAsync()).Access!.Restriction);
        await cora.AcknowledgeAsync(Rules, 3);
        Assert.Equal(HttpStatusCode.Created, (await SaveDraftAsync(cora, "Allowed again")).Status);

        // A member who joins after a revision was published is not asked for it.
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var late = await share.AddMemberAsync(admin, "contributor", "lena");
        Assert.Equal("none", (await late.BootstrapAsync()).Access!.Restriction);
        Assert.Equal(HttpStatusCode.Created, (await SaveDraftAsync(late, "Fresh member")).Status);

        // The acknowledgments are recorded per revision with their time.
        var recorded = await DatabaseSnapshot.TakeAsync(share.Database,
            $"SELECT kind || ':' || revision FROM document_acknowledgments WHERE member_id = '{cora.Session!.Member.Id}' ORDER BY kind, revision");
        Assert.Equal(["community_rules:2", "community_rules:3", "privacy_policy:1"], recorded);
    }

    [Fact]
    [Trait("Case", "M2-05")]
    public async Task Writes_through_every_web_endpoint_stay_blocked_except_resolving_the_restriction()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var cora = await share.AddMemberAsync(admin, "contributor", "cora");
        var draft = await cora.CreateDraftAsync(CatalogScenario.NewVideo("Pending work"));
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.PublishDocumentAsync(Rules, "# Rules", "read_only");

        var update = await cora.FailAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = draft.Version, items = new[] { CatalogScenario.NewVideo("Changed") } }, HttpStatusCode.Forbidden);
        Assert.Equal("acknowledgment_required", update.Code);
        Assert.Equal("acknowledgment_required", (await cora.FailAsync(HttpMethod.Delete, $"/api/web/contributions/drafts/{draft.Id}", null, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("acknowledgment_required", (await cora.FailAsync(HttpMethod.Post, "/api/web/account/api-keys", new { name = "New" }, HttpStatusCode.Forbidden)).Code);

        // A member who joined after the revision is not asked for it.
        var second = await share.AddMemberAsync(admin, "reader", "other");
        Assert.Equal("none", (await second.BootstrapAsync()).Access!.Restriction);

        // Signing out and acknowledging remain possible.
        await cora.AcknowledgeAsync(Rules, 1);
        await cora.ExpectStatusAsync(HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}",
            new { version = draft.Version, items = new[] { CatalogScenario.NewVideo("Changed") } }, HttpStatusCode.OK);
        await cora.SignOutAsync();
    }

    [Fact]
    [Trait("Case", "M2-05")]
    public async Task Registration_requires_reading_and_acknowledging_the_required_documents()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        await admin.PublishDocumentAsync(Rules, "# Rules\n\nNo spam.");
        await admin.ExpectStatusAsync(HttpMethod.Put, $"/api/web/admin/documents/{Rules}/settings", new { requiredForRegistration = true }, HttpStatusCode.OK);
        await admin.PublishDocumentAsync(Privacy, "# Privacy");
        var invitation = await admin.InviteAsync("reader");

        // A visitor can read the required document although it is not on the public landing page; others stay hidden.
        var visitor = share.NewMember();
        var landing = (await visitor.BootstrapAsync()).Landing;
        Assert.Equal([Rules], landing.RegistrationDocuments.Select(d => d.Kind));
        Assert.Empty(landing.Documents);
        Assert.Contains("No spam.", (await visitor.GetAsync<DocumentDto>($"/api/web/documents/{Rules}")).Body, StringComparison.Ordinal);
        await visitor.ExpectStatusAsync(HttpMethod.Get, $"/api/web/documents/{Privacy}", null, HttpStatusCode.NotFound);

        var missing = await visitor.FailAsync(HttpMethod.Post, "/api/web/registration",
            new { invitationToken = invitation.Token, username = "newbie", password = TestShare.PasswordFor("newbie") }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(("acknowledgedDocuments.community_rules", "acknowledgment_required"), (missing.Fields![0].Field, missing.Fields[0].Code));
        var stale = await visitor.FailAsync(HttpMethod.Post, "/api/web/registration", new
        {
            invitationToken = invitation.Token,
            username = "newbie",
            password = TestShare.PasswordFor("newbie"),
            acknowledgedDocuments = new[] { new { kind = Rules, revision = 0 } },
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("acknowledgment_required", Assert.Single(stale.Fields!).Code);

        var session = await visitor.PostAsync<SessionDto>("/api/web/registration", new
        {
            invitationToken = invitation.Token,
            username = "newbie",
            password = TestShare.PasswordFor("newbie"),
            acknowledgedDocuments = new[] { new { kind = Rules, revision = 1 } },
        });
        Assert.Equal("newbie", session.Member.Username);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM document_acknowledgments WHERE member_id = '{session.Member.Id}' AND kind = 'community_rules' AND revision = 1"));
    }

    [Fact]
    [Trait("Case", "M2-05")]
    public async Task Automatic_approval_stays_blocked_until_acknowledgment_and_rechecks_eligibility_on_return()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var first = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("a", "video", new { title = "Moss bridge" }));
        var second = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("b", "video", new { title = "Iron gate" }));

        // A read-only acknowledgment request restricts both authors before their approvals are due.
        share.Clock.Advance(TimeSpan.FromHours(1));
        var rules = await world.Admin.PublishDocumentAsync(Rules, "# Rules\n\nCite your sources.", "read_only");

        // The due approvals wait: nothing publishes while the restriction lasts, however often the worker runs.
        share.Clock.Advance(TimeSpan.FromHours(17));
        for (var check = 0; check < 8; check++)
        {
            share.Clock.Advance(TimeSpan.FromHours(6));
            await share.RunDueActionsAsync();
        }
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE type = 'video'"));
        foreach (var id in new[] { first, second })
        {
            Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, id));
            Assert.Equal(["submission.automatic_approval:pending"], await ReviewScenario.ActionsAsync(share, id));
            Assert.Equal(share.Clock.GetUtcNow() + AutomaticApprovalRecheck, (await ReviewScenario.PendingDueAsync(share, id))["submission.automatic_approval"]);
        }

        // While the authors are away, Cleo becomes a Trusted Contributor and direct publication is switched off without
        // the change handlers seeing it, so only the recheck at the due time can notice.
        await M2Scenario.ExecuteAsync(share.Database, $"UPDATE members SET role = 'trusted_contributor' WHERE id = '{world.Cleo.Id()}'");
        await M2Scenario.SetSettingAsync(share, "contributions.direct_publication", "false");

        // On return both acknowledge; the next check rechecks everything before publishing.
        await world.Carla.SignInAsync("carla");
        await world.Cleo.SignInAsync("cleo");
        await world.Carla.AcknowledgeAsync(Rules, rules.Revision);
        await world.Cleo.AcknowledgeAsync(Rules, rules.Revision);
        share.Clock.Advance(AutomaticApprovalRecheck);
        await share.RunDueActionsAsync();

        // Carla's work publishes automatically once.
        Assert.Equal("approved", (await world.Carla.OwnAsync(first))["status"]!.GetValue<string>());
        Assert.Equal("automatic", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT decision_kind FROM submissions WHERE id = '{first}'"));
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Moss bridge'"));
        // Cleo's work now needs a different reviewer: the timer is gone and the submission stays in the queue.
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, second));
        Assert.DoesNotContain("submission.automatic_approval:pending", await ReviewScenario.ActionsAsync(share, second));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Iron gate'"));
        var queued = (await world.Admin.QueueAsync())["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == second)!;
        Assert.True(queued["manualReview"]!.GetValue<bool>());
        Assert.Null(queued["automaticApprovalAt"]);
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/trusted_review_required", await ReviewScenario.SubmissionStateAsync(share, second));
    }

    [Fact]
    [Trait("Case", "M2-05")]
    public async Task Every_contribution_and_review_write_stays_blocked_until_acknowledgment()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var maya = await share.AddModeratorAsync(world.Admin, "maya");
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" })))["v"];
        var draft = await world.Carla.CreateDraftAsync(M2Scenario.Create("d", "video", new { title = "Unfinished" }));
        var open = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(video, "video", 1, new { title = "Signal studies" }));
        var rejected = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("r", "video", new { title = "Tin soldier" }));
        await world.Admin.RejectAsync(rejected, 1);
        var cleos = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Paper lantern" }));
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        var rules = await world.Admin.PublishDocumentAsync(Rules, "# Rules\n\nCite your sources.", "read_only");

        var items = new[] { M2Scenario.Create("d", "video", new { title = "Changed" }) };
        var authorWrites = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, "/api/web/contributions/drafts", new { items }),
            (HttpMethod.Put, $"/api/web/contributions/drafts/{draft.Id}", new { version = draft.Version, items }),
            (HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/merge", new { baseItems = items, items, resolutions = Array.Empty<object>() }),
            (HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/resolve", new { version = draft.Version, resolutions = Array.Empty<object>() }),
            (HttpMethod.Post, $"/api/web/contributions/drafts/{draft.Id}/submit", new { version = draft.Version, previewToken = "token" }),
            (HttpMethod.Delete, $"/api/web/contributions/drafts/{draft.Id}", null),
            (HttpMethod.Post, $"/api/web/contributions/submissions/{open}/revise",
                new { revision = 1, items = new[] { M2Scenario.Edit(video, "video", 1, new { title = "Signal" }) }, previewToken = "token" }),
            (HttpMethod.Post, $"/api/web/contributions/submissions/{open}/withdraw", new { }),
            (HttpMethod.Post, $"/api/web/contributions/submissions/{rejected}/copy", new { }),
            (HttpMethod.Post, $"/api/web/contributions/submissions/{open}/comments", new { body = "One more source." }),
            (HttpMethod.Post, $"/api/web/records/{video}/versions", new { oshash = PacanidoFixture.KnownOsHash }),
            (HttpMethod.Post, "/api/web/account/api-keys", new { name = "Library" }),
        };
        var reviewerWrites = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, $"/api/web/review/submissions/{cleos}/approve", new { revision = 1 }),
            (HttpMethod.Post, $"/api/web/review/submissions/{cleos}/reject", new { revision = 1, reason = "Not suitable." }),
            (HttpMethod.Post, $"/api/web/review/submissions/{cleos}/request-changes", new { revision = 1, reason = "Add the year." }),
            (HttpMethod.Post, $"/api/web/review/submissions/{cleos}/require-manual-review", new { revision = 1 }),
            (HttpMethod.Post, $"/api/web/review/submissions/{cleos}/close", new { revision = 1, reason = "Closing." }),
            (HttpMethod.Post, $"/api/web/review/submissions/{cleos}/comments", new { body = "Which year?" }),
            (HttpMethod.Put, "/api/web/review/preferences", new { sort = "submitted_asc" }),
        };
        var before = await DatabaseSnapshot.TakeAsync(share.Database, Changes);
        foreach (var (method, path, body) in authorWrites)
        {
            Assert.Equal("acknowledgment_required", (await world.Carla.FailAsync(method, path, body, HttpStatusCode.Forbidden)).Code);
        }
        foreach (var (method, path, body) in reviewerWrites)
        {
            Assert.Equal("acknowledgment_required", (await maya.FailAsync(method, path, body, HttpStatusCode.Forbidden)).Code);
        }
        Assert.Equal(before, await DatabaseSnapshot.TakeAsync(share.Database, Changes));

        // Reading stays possible: own work, the queue, the review page, and notifications.
        await world.Carla.OwnAsync(open);
        await maya.QueueAsync();
        await maya.ReviewAsync(cleos);
        await world.Carla.NoticesAsync();

        // Acknowledging restores every write at once.
        await world.Carla.AcknowledgeAsync(Rules, rules.Revision);
        await maya.AcknowledgeAsync(Rules, rules.Revision);
        await world.Carla.CommentAsync(open, "One more source.", asReviewer: false);
        await world.Carla.WithdrawAsync(open);
        await maya.ApproveAsync(cleos, 1);
        Assert.Equal(HttpStatusCode.Created, (await world.Carla.AddVersionAsync(video, new { oshash = PacanidoFixture.KnownOsHash })).Status);
    }

    [Fact]
    [Trait("Case", "M2-05")]
    public async Task Full_restriction_postpones_a_due_approval_and_publishes_it_once_after_acknowledgment()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        await world.Admin.EnableAutomaticApprovalAsync(24);
        var queued = await world.Carla.SubmitForReviewAsync(M2Scenario.Create("a", "video", new { title = "Lantern harbor" }));
        share.Clock.Advance(TimeSpan.FromHours(1));
        var privacy = await world.Admin.PublishDocumentAsync(Privacy, "# Privacy", "full");

        share.Clock.Advance(TimeSpan.FromHours(24));
        for (var check = 0; check < 4; check++)
        {
            await share.RunDueActionsAsync();
            share.Clock.Advance(AutomaticApprovalRecheck);
        }
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, queued));
        Assert.Equal(["submission.automatic_approval:pending"], await ReviewScenario.ActionsAsync(share, queued));
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Lantern harbor'"));

        await world.Carla.SignInAsync("carla");
        await world.Carla.AcknowledgeAsync(Privacy, privacy.Revision);
        share.Clock.Advance(AutomaticApprovalRecheck);
        await share.RunDueActionsAsync();
        await share.RunDueActionsAsync();
        Assert.Equal("approved", (await world.Carla.OwnAsync(queued))["status"]!.GetValue<string>());
        Assert.Equal(1L, await ReviewScenario.CountAsync(share, "SELECT count(*) FROM records WHERE document->>'title' = 'Lantern harbor'"));
        Assert.Single(await world.Carla.NoticesAsync("submission_approved", queued));
    }

    private const string Changes = """
        SELECT 'draft:' || id || ':' || version FROM drafts
        UNION ALL SELECT 'submission:' || id || ':' || status || ':' || current_revision || ':' || phase || ':' || coalesce(review_reason, '-') FROM submissions
        UNION ALL SELECT 'comment:' || id FROM submission_comments
        UNION ALL SELECT 'version:' || video_id || ':' || id FROM video_versions
        UNION ALL SELECT 'key:' || id FROM api_keys
        UNION ALL SELECT 'preferences:' || member_id FROM review_queue_preferences
        UNION ALL SELECT 'record:' || id || ':' || revision FROM records
        ORDER BY 1
        """;

    private static readonly TimeSpan AutomaticApprovalRecheck = TimeSpan.FromMinutes(15);
}
