using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Members;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Members;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-06 through the Administrators' endpoints: suspension stops sessions and keys at once, keys work again after it
/// ends, permanent revocation keeps them invalid, the default closure closes open submissions and releases their locks,
/// keeping them for manual review cancels automatic approval but keeps locks and correction deadlines, lifting the
/// suspension changes neither, demotion to Reader closes open catalog work with a notice, and promotion never publishes
/// queued work or bypasses a request for changes. Hash reports arrive in M3 and are recorded as remaining work.
/// </summary>
public sealed class M2SuspensionTests(PostgresFixture postgres)
{
    private static TestShareOptions Recording(LifecycleRecorder recorder) => new() { ConfigureServices = recorder.Install };

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Suspension_stops_sessions_and_keys_at_once_and_keys_work_again_when_it_ends()
    {
        var recorder = new LifecycleRecorder();
        await using var share = await TestShare.StartAsync(postgres, Recording(recorder));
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
        Assert.Equal([$"{MemberNotices.Suspended}:{cassId}"], await IntegrationScenario.StoredNoticesAsync(share, cassId));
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
        await using var share = await TestShare.StartAsync(postgres, Recording(recorder));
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
        Assert.Contains(MemberNotices.SuspensionLifted, (await again.NoticesAsync()).Select(n => n["kind"]!.GetValue<string>()));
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
        await using var share = await TestShare.StartAsync(postgres, Recording(recorder));
        var admin = await share.CompleteSetupAsync();
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");
        var cassId = await admin.MemberIdAsync("cass");
        var queued = await cass.PreviewAndSubmitAsync(await cass.CreateDraftAsync(CatalogScenario.NewVideo("Harbor Lights")));

        // Promotion to Trusted Contributor and on to Moderator leaves the queued submission pending.
        // The clock moves between changes so that the notices and audit entries have a defined order.
        await admin.ChangeRoleAsync(cassId, "trusted_contributor");
        share.Clock.Advance(TimeSpan.FromMinutes(1));
        await admin.ChangeRoleAsync(cassId, "moderator");
        share.Clock.Advance(TimeSpan.FromMinutes(1));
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
        // The notices arrive in the member's real notification center.
        var roleNotices = await cass.NoticesAsync(MemberNotices.RoleChanged);
        Assert.Equal(3, roleNotices.Count);
        Assert.Equal(("moderator", "reader"), (roleNotices[0]["data"]!["previousRole"]!.GetValue<string>(), roleNotices[0]["data"]!["newRole"]!.GetValue<string>()));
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

    private static async Task<(M2World World, Dictionary<string, string> Ids)> StartWithWorkAsync(TestShare share)
    {
        var world = await M2World.CreateAsync(share);
        var ids = await world.Admin.PublishDirectlyAsync(
            M2Scenario.Create("a", "video", new { title = "Clockwork owl" }),
            M2Scenario.Create("b", "video", new { title = "Velvet curtain" }));
        await world.Admin.EnableAutomaticApprovalAsync(24);
        return (world, ids);
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Default_closure_on_suspension_closes_open_submissions_and_releases_their_locks()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartWithWorkAsync(share);
        var carlaId = world.Carla.Id();
        var waiting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var correcting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(correcting, 1);
        var bystander = await world.Cleo.SubmitForReviewAsync(M2Scenario.Create("c", "video", new { title = "Paper lantern" }));

        // The Administrator suspends Carla for two days without choosing a policy: closing open work is the default.
        await world.Admin.SuspendAsync(carlaId, new { until = share.Clock.GetUtcNow().AddDays(2) });

        foreach (var id in new[] { waiting, correcting })
        {
            Assert.Equal("closed", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT status FROM submissions WHERE id = '{id}'"));
            Assert.Equal("suspension", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM submissions WHERE id = '{id}'"));
            Assert.Empty(await IntegrationScenario.PendingSubmissionActionsAsync(share, id));
            Assert.Equal(1, await IntegrationScenario.StoredNoticeCountAsync(share, carlaId, "submission_closed", id));
        }
        Assert.Contains("submission.automatic_approval:cancelled", await ReviewScenario.ActionsAsync(share, waiting));
        Assert.Contains("submission.correction_closure:cancelled", await ReviewScenario.ActionsAsync(share, correcting));
        Assert.Contains("submission.correction_reminder:cancelled", await ReviewScenario.ActionsAsync(share, correcting));
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal(["submission.automatic_approval:pending"], await IntegrationScenario.PendingSubmissionActionsAsync(share, bystander));
        Assert.Equal(1, (await IntegrationScenario.StoredNoticesAsync(share, carlaId)).Count(n => n.StartsWith(MemberNotices.Suspended, StringComparison.Ordinal)));

        // The records are free for others at once.
        var cleosEdit = await world.Cleo.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "The velvet curtain" }));

        // Nothing of Carla's publishes later, and the closed submissions stay closed after the suspension ends.
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        Assert.Equal("approved", (await world.Cleo.OwnAsync(cleosEdit))["status"]!.GetValue<string>());
        Assert.Equal("The velvet curtain", (await world.Admin.RecordAsync(ids["b"]))["title"]!.GetValue<string>());
        Assert.Equal("approved", (await world.Cleo.OwnAsync(bystander))["status"]!.GetValue<string>());
        await world.Carla.SignInAsync("carla");
        foreach (var id in new[] { waiting, correcting })
        {
            Assert.Equal("closed", (await world.Carla.OwnAsync(id))["status"]!.GetValue<string>());
            Assert.Equal(1, await IntegrationScenario.StoredNoticeCountAsync(share, carlaId, "submission_closed", id));
        }
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE author_id = '{carlaId}' AND status = 'pending'"));
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Keeping_submissions_for_manual_review_retains_locks_and_correction_deadlines_without_automatic_approval()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartWithWorkAsync(share);
        var carlaId = world.Carla.Id();
        var waiting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        share.Clock.Advance(TimeSpan.FromHours(1));
        var correcting = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(correcting, 1);
        var deadlines = await ReviewScenario.PendingDueAsync(share, correcting);
        Assert.Equal(2, deadlines.Count);

        await world.Admin.SuspendAsync(carlaId, new { openSubmissions = "keep" });

        // The waiting submission keeps its lock and stays in the queue, but its automatic approval is gone for good.
        Assert.Equal("pending/awaiting_review/author_suspended", await ReviewScenario.SubmissionStateAsync(share, waiting));
        Assert.Empty(await IntegrationScenario.PendingSubmissionActionsAsync(share, waiting));
        var queued = (await world.Admin.QueueAsync())["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == waiting)!;
        Assert.True(queued["manualReview"]!.GetValue<bool>());
        Assert.Null(queued["automaticApprovalAt"]);
        // The submission awaiting corrections keeps both deadlines unchanged, and both locks stay.
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, correcting));
        Assert.Equal(deadlines, await ReviewScenario.PendingDueAsync(share, correcting));
        Assert.Equal(new[] { ids["a"], ids["b"] }.Order(StringComparer.Ordinal), (await M2Scenario.LockedRecordsAsync(share)).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(await IntegrationScenario.StoredNoticesAsync(share, carlaId), n => n.StartsWith("submission_closed", StringComparison.Ordinal));

        // Past the original approval time nothing publishes; the correction deadline closes the other one as stored.
        share.Clock.Advance(TimeSpan.FromHours(30));
        await share.RunDueActionsAsync();
        Assert.Equal("pending/awaiting_review/author_suspended", await ReviewScenario.SubmissionStateAsync(share, waiting));
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        share.Clock.Advance(TimeSpan.FromHours(20));
        await share.RunDueActionsAsync();
        Assert.Equal("correction_deadline", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM submissions WHERE id = '{correcting}'"));

        // Lifting the suspension leaves the kept submission under manual review, also for a new revision.
        await world.Admin.SignInAsync(ShareScenario.AdministratorName);
        await world.Admin.LiftSuspensionAsync(carlaId);
        await world.Carla.SignInAsync("carla");
        await world.Carla.ReviseAsync(waiting, 1, M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls (1931)" }));
        Assert.Equal("pending/awaiting_review/author_suspended", await ReviewScenario.SubmissionStateAsync(share, waiting));
        Assert.Empty(await IntegrationScenario.PendingSubmissionActionsAsync(share, waiting));
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        await world.Admin.SignInAsync(ShareScenario.AdministratorName);
        await world.Admin.ApproveAsync(waiting, 2);
        Assert.Equal("Clockwork owls (1931)", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M2-06")]
    public async Task Demotion_to_Reader_closes_open_catalog_work_and_promotion_never_bypasses_review()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var (world, ids) = await StartWithWorkAsync(share);
        var carlaId = world.Carla.Id();
        var queued = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["a"], "video", 1, new { title = "Clockwork owls" }));
        var corrected = await world.Carla.SubmitForReviewAsync(M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtains" }));
        await world.Admin.RequestChangesAsync(corrected, 1);

        // Promotion to Trusted Contributor, who may publish directly: queued work stays queued with its timer.
        await world.Admin.ChangeRoleAsync(carlaId, "trusted_contributor");
        Assert.Equal("pending/awaiting_review/automatic_approval", await ReviewScenario.SubmissionStateAsync(share, queued));
        Assert.Equal("pending/awaiting_corrections/changes_requested", await ReviewScenario.SubmissionStateAsync(share, corrected));
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        // Promotion does not bypass the request for changes: the revision still needs a Moderator or Administrator.
        await world.Carla.ReviseAsync(corrected, 1, M2Scenario.Edit(ids["b"], "video", 1, new { title = "Velvet curtain (1952)" }));
        Assert.Equal("pending/awaiting_review/changes_requested", await ReviewScenario.SubmissionStateAsync(share, corrected));
        Assert.Equal("Velvet curtain", (await world.Admin.RecordAsync(ids["b"]))["title"]!.GetValue<string>());
        // Promotion to Moderator still cannot decide the own submission.
        await world.Admin.ChangeRoleAsync(carlaId, "moderator");
        Assert.Equal("own_submission", (await world.Carla.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{corrected}/approve",
            new { revision = 2 }, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("pending/awaiting_review/changes_requested", await ReviewScenario.SubmissionStateAsync(share, corrected));

        // Demotion to Reader closes all open catalog work with one notice each and releases the locks.
        await world.Admin.ChangeRoleAsync(carlaId, "reader");
        foreach (var id in new[] { queued, corrected })
        {
            Assert.Equal("demotion", await DatabaseSnapshot.ScalarAsync<string>(share.Database, $"SELECT closed_reason FROM submissions WHERE id = '{id}'"));
            Assert.Single(await world.Carla.NoticesAsync("submission_closed", id));
            Assert.Empty(await IntegrationScenario.PendingSubmissionActionsAsync(share, id));
        }
        Assert.Empty(await M2Scenario.LockedRecordsAsync(share));
        Assert.Equal("reader", (await world.Carla.RefreshAsync()).Session!.Member.Role);
        Assert.Equal(3, (await world.Carla.NoticesAsync(MemberNotices.RoleChanged)).Count);
        share.Clock.Advance(TimeSpan.FromDays(3));
        await share.RunDueActionsAsync();
        Assert.Equal("Clockwork owl", (await world.Admin.RecordAsync(ids["a"]))["title"]!.GetValue<string>());
        Assert.Equal("Velvet curtain", (await world.Admin.RecordAsync(ids["b"]))["title"]!.GetValue<string>());

        // Promoting the Reader again revives nothing.
        await world.Admin.ChangeRoleAsync(carlaId, "trusted_contributor");
        Assert.Equal(0L, await ReviewScenario.CountAsync(share, $"SELECT count(*) FROM submissions WHERE author_id = '{carlaId}' AND status = 'pending'"));
    }
}
