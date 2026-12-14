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
        var notices = new RecordingNotifier();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = notices.Install });
        var admin = await share.CompleteSetupAsync();
        var cora = await share.AddMemberAsync(admin, "contributor", "cora");
        var key = await cora.CreateApiKeyAsync("Library");
        using var api = share.NewApiClient(key.Secret);
        Assert.Equal(HttpStatusCode.Created, (await SaveDraftAsync(cora, "Before the rules")).Status);
        share.Clock.Advance(TimeSpan.FromMinutes(1));

        // Revision 1 of the rules asks for a read-only acknowledgment.
        var rules = await admin.PublishDocumentAsync(Rules, "# Rules\n\nBe kind.", "read_only");
        Assert.Equal((1, "read_only", 1), (rules.Revision, rules.Acknowledgment, rules.MembersAsked));
        Assert.Contains(notices.Notices, n => n.MemberId == cora.Session!.Member.Id && n.Kind == "document_acknowledgment_required" && n.SubjectId == Rules);
        Assert.DoesNotContain(notices.Notices, n => n.MemberId == admin.Session!.Member.Id);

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

    [Fact(Skip = "Automatic approval belongs to the contribution engine built in parallel; this case part is tested after the merge.")]
    [Trait("Case", "M2-05")]
    public Task Automatic_approval_stays_blocked_until_acknowledgment_and_rechecks_eligibility_on_return() => Task.CompletedTask;
}
