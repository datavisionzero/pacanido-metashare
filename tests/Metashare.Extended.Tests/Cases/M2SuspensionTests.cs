using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Members;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Members;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-06 as far as it concerns accounts, sessions, and keys: suspension stops sessions and keys at once, keys work
/// again after it ends, permanent revocation keeps them invalid, the open-submission policy and role changes reach the
/// lifecycle handlers inside the transaction, and promotion never publishes queued work. The catalog-side effects of
/// those handlers belong to the contribution engine and have their own stubs below.
/// </summary>
public sealed class M2SuspensionTests(PostgresFixture postgres)
{
    private const string CatalogPending = "Needs the contribution engine's IMemberLifecycleHandler (record locks, correction deadlines, hash reports).";

    private static TestShareOptions Recording(LifecycleRecorder recorder, RecordingNotifier notifier) => new()
    {
        ConfigureServices = services =>
        {
            recorder.Install(services);
            notifier.Install(services);
        },
    };

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Suspension_stops_sessions_and_keys_at_once_and_keys_work_again_when_it_ends()
    {
        var recorder = new LifecycleRecorder();
        var notifier = new RecordingNotifier();
        await using var share = await TestShare.StartAsync(postgres, Recording(recorder, notifier));
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var key = await cass.CreateApiKeyAsync("Library");
        var cassId = await admin.MemberIdAsync("cass");
        var until = share.Clock.GetUtcNow().AddDays(3);

        // The default policy closes open submissions; it is what the web app preselects every time.
        var detail = await admin.SuspendAsync(cassId, new { until });
        Assert.Equal("suspended", detail.Status);
        Assert.Equal(until, detail.Suspension!.Until);

        Assert.Equal(HttpStatusCode.Unauthorized, await cass.OrdinaryStatusAsync());
        Assert.Null((await cass.SecurityBootstrapAsync()).Session);
        Assert.Equal(HttpStatusCode.Forbidden, await share.KeyStatusAsync(key.Secret));
        var signIn = await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/session",
            new { username = "cass", password = TestShare.PasswordFor("cass") }, HttpStatusCode.Forbidden);
        Assert.Equal("account_suspended", signIn.Code);

        var call = Assert.Single(recorder.Calls);
        Assert.Equal(("suspended", cassId, SuspensionWorkPolicy.CloseOpenSubmissions), (call.Event, call.MemberId, call.Policy));
        Assert.True(call.InTransaction);
        Assert.True(call.StoredSuspended);
        Assert.Contains(notifier.Notices, n => n.MemberId == cassId && n.Kind == MemberNotices.Suspended);
        var audit = Assert.Single((await admin.AuditAsync("member.suspended")).Items);
        Assert.Equal("close", audit.Details!["openSubmissions"]!.GetValue<string>());
        Assert.False(audit.Details!["revokeApiKeys"]!.GetValue<bool>());

        // The suspension ends by the clock alone, before any scheduled cleanup runs.
        share.Clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(HttpStatusCode.OK, await share.KeyStatusAsync(key.Secret));
        var again = share.NewMember();
        await again.SignInAsync("cass");
        Assert.Equal(HttpStatusCode.OK, await again.OrdinaryStatusAsync());
        Assert.Equal("active", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{cassId}")).Status);
        Assert.True(await share.RunDueActionsAsync() >= 1);
        Assert.Single((await admin.AuditAsync("member.suspension_ended")).Items);
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Permanent_revocation_keeps_keys_invalid_and_the_manual_review_choice_reaches_the_handlers()
    {
        var recorder = new LifecycleRecorder();
        var notifier = new RecordingNotifier();
        await using var share = await TestShare.StartAsync(postgres, Recording(recorder, notifier));
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var key = await cass.CreateApiKeyAsync("Library");
        var cassId = await admin.MemberIdAsync("cass");

        await admin.SuspendAsync(cassId, new { openSubmissions = "keep", revokeApiKeys = true });
        Assert.Equal(HttpStatusCode.Unauthorized, await share.KeyStatusAsync(key.Secret));
        Assert.Equal(SuspensionWorkPolicy.KeepForManualReview, Assert.Single(recorder.Calls).Policy);
        Assert.Equal("invalid_value", Assert.Single((await admin.FailAsync(HttpMethod.Post, $"/api/web/admin/members/{cassId}/suspension",
            new { openSubmissions = "publish" }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);

        // An indefinite suspension lasts until lifted; lifting restores sign-in but not the revoked keys.
        share.Clock.Advance(TimeSpan.FromDays(30));
        await admin.SignInAsync(ShareScenario.AdministratorName);
        Assert.Equal("suspended", (await admin.GetAsync<MemberDetailDto>($"/api/web/admin/members/{cassId}")).Status);
        await admin.ExpectStatusAsync(HttpMethod.Delete, $"/api/web/admin/members/{cassId}/suspension", null, HttpStatusCode.OK);
        var again = share.NewMember();
        await again.SignInAsync("cass");
        Assert.Equal(HttpStatusCode.OK, await again.OrdinaryStatusAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await share.KeyStatusAsync(key.Secret));
        Assert.Equal("revoked", Assert.Single((await again.GetAsync<ApiKeyListDto>("/api/web/account/api-keys")).Items).Status);
        Assert.Contains(notifier.Notices, n => n.MemberId == cassId && n.Kind == MemberNotices.SuspensionLifted);
        Assert.Single((await admin.AuditAsync("member.suspension_lifted")).Items);

        // Only Administrators suspend.
        var mira = await share.AddMemberAsync(admin, "trusted_contributor", "mira");
        await mira.ExpectStatusAsync(HttpMethod.Post, $"/api/web/admin/members/{cassId}/suspension", new { }, HttpStatusCode.Forbidden);
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Role_changes_reach_the_handlers_inside_the_transaction_and_promotion_never_publishes_queued_work()
    {
        var recorder = new LifecycleRecorder();
        var notifier = new RecordingNotifier();
        await using var share = await TestShare.StartAsync(postgres, Recording(recorder, notifier));
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var cassId = await admin.MemberIdAsync("cass");
        var queued = await cass.PreviewAndSubmitAsync(await cass.CreateDraftAsync(CatalogScenario.NewVideo("Harbor Lights")));

        // Promotion to Trusted Contributor and on to Moderator leaves the queued submission pending.
        await admin.ChangeRoleAsync(cassId, "trusted_contributor");
        await admin.ChangeRoleAsync(cassId, "moderator");
        var submission = await cass.GetAsync<SubmissionDto>($"/api/web/contributions/submissions/{queued.SubmissionId}");
        Assert.Equal("pending", submission.Status);

        // Demotion to Reader applies to the existing session at the next request.
        await admin.ChangeRoleAsync(cassId, "reader");
        Assert.Equal("reader", (await cass.RefreshAsync()).Session!.Member.Role);
        await cass.ExpectStatusAsync(HttpMethod.Get, "/api/web/review/submissions", null, HttpStatusCode.Forbidden);

        Assert.Equal(
            [(Role.Contributor, Role.TrustedContributor), (Role.TrustedContributor, Role.Moderator), (Role.Moderator, Role.Reader)],
            recorder.Calls.Select(c => (c.PreviousRole!.Value, c.NewRole!.Value)));
        Assert.All(recorder.Calls, c =>
        {
            Assert.Equal("role_changed", c.Event);
            Assert.Equal(cassId, c.MemberId);
            Assert.True(c.InTransaction);
            Assert.Equal(c.NewRole, c.StoredRole);
        });
        Assert.Equal(3, notifier.Notices.Count(n => n.MemberId == cassId && n.Kind == MemberNotices.RoleChanged));
        var changes = (await admin.AuditAsync("member.role_changed")).Items;
        Assert.Equal(3, changes.Count);
        var last = changes[0].Changes![0]!;
        Assert.Equal(("moderator", "reader"), (last["before"]!.GetValue<string>(), last["after"]!.GetValue<string>()));

        // Unknown roles are rejected, and only Administrators change roles.
        Assert.Equal("invalid_role", Assert.Single((await admin.FailAsync(HttpMethod.Put, $"/api/web/admin/members/{cassId}/role",
            new { role = "owner" }, HttpStatusCode.UnprocessableEntity)).Fields!).Code);
        var mira = await share.AddMemberAsync(admin, "trusted_contributor", "mira");
        await mira.ExpectStatusAsync(HttpMethod.Put, $"/api/web/admin/members/{cassId}/role", new JsonObject { ["role"] = "administrator" }, HttpStatusCode.Forbidden);
    }

    [Fact(Skip = CatalogPending)]
    [Trait("Case", "M2-06")]
    public void Default_closure_on_suspension_closes_open_submissions_and_releases_their_locks()
    {
    }

    [Fact(Skip = CatalogPending)]
    [Trait("Case", "M2-06")]
    public void Keeping_submissions_for_manual_review_retains_locks_and_correction_deadlines_without_automatic_approval()
    {
    }

    [Fact(Skip = CatalogPending)]
    [Trait("Case", "M2-06")]
    public void Demotion_to_Reader_closes_open_catalog_work_and_preserves_hash_reports()
    {
    }
}
