using System.Net;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M2-04: two Administrators disabling each other at the same moment leave at least one active; deleting, suspending,
/// or demoting the last active Administrator fails; a sole Administrator reviews other members' proposals but never
/// their own queued work.
/// </summary>
public sealed class M2AdministratorTests(PostgresFixture postgres)
{
    private static async Task<int> ActiveAdministratorsAsync(TestShare share)
    {
        var now = share.Clock.GetUtcNow();
        var admins = await share.QueryAsync(db => db.Set<MemberEntity>().AsNoTracking()
            .Where(m => m.Role == Core.Members.Role.Administrator).ToListAsync());
        return admins.Count(a => a.IsActiveAt(now));
    }

    private static async Task<(TestShare Share, MemberClient First, MemberClient Second, Guid FirstId, Guid SecondId)> TwoAdministratorsAsync(PostgresFixture postgres)
    {
        var share = await TestShare.StartAsync(postgres);
        var first = await share.CompleteSetupAsync();
        var second = await share.AddMemberAsync(first, "trusted_contributor", "vale");
        var secondId = await first.MemberIdAsync("vale");
        await first.ChangeRoleAsync(secondId, "administrator");
        return (share, first, second, await first.MemberIdAsync(ShareScenario.AdministratorName), secondId);
    }

    [Fact]
    [Trait("Case", "M2-04")]
    public async Task Two_Administrators_suspending_each_other_at_once_leave_at_least_one_active()
    {
        for (var round = 0; round < 3; round++)
        {
            var (share, first, second, firstId, secondId) = await TwoAdministratorsAsync(postgres);
            await using (share)
            {
                var results = await Task.WhenAll(
                    first.SendAsync(HttpMethod.Post, $"/api/web/admin/members/{secondId}/suspension", new { }),
                    second.SendAsync(HttpMethod.Post, $"/api/web/admin/members/{firstId}/suspension", new { }));
                var statuses = results.Select(r => r.StatusCode).ToList();
                foreach (var response in results)
                {
                    response.Dispose();
                }
                Assert.Equal(1, await ActiveAdministratorsAsync(share));
                Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
            }
        }
    }

    [Fact]
    [Trait("Case", "M2-04")]
    public async Task Two_Administrators_demoting_each_other_at_once_leave_at_least_one_active()
    {
        for (var round = 0; round < 3; round++)
        {
            var (share, first, second, firstId, secondId) = await TwoAdministratorsAsync(postgres);
            await using (share)
            {
                var results = await Task.WhenAll(
                    first.SendAsync(HttpMethod.Put, $"/api/web/admin/members/{secondId}/role", new { role = "reader" }),
                    second.SendAsync(HttpMethod.Put, $"/api/web/admin/members/{firstId}/role", new { role = "reader" }));
                foreach (var response in results)
                {
                    response.Dispose();
                }
                Assert.Equal(1, await ActiveAdministratorsAsync(share));
            }
        }
    }

    [Fact]
    [Trait("Case", "M2-04")]
    public async Task The_last_active_Administrator_cannot_be_demoted_suspended_or_deleted()
    {
        var (share, first, second, firstId, secondId) = await TwoAdministratorsAsync(postgres);
        await using var _ = share;

        // With a second Administrator suspended, the first is the last active one.
        await first.SuspendAsync(secondId, new { });
        Assert.Equal("last_administrator", (await first.FailAsync(HttpMethod.Put, $"/api/web/admin/members/{firstId}/role",
            new { role = "moderator" }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("cannot_suspend_self", (await first.FailAsync(HttpMethod.Post, $"/api/web/admin/members/{firstId}/suspension",
            new { }, HttpStatusCode.Conflict)).Code);
        var preview = await first.GetAsync<DeletionPreviewDto>("/api/web/account/deletion");
        Assert.Equal("last_administrator", preview.Blocked);
        Assert.Equal("last_administrator", (await first.FailAsync(HttpMethod.Post, "/api/web/account/deletion",
            new { currentPassword = TestShare.PasswordFor(ShareScenario.AdministratorName), confirm = true }, HttpStatusCode.Conflict)).Code);
        Assert.Equal("administrator", (await first.GetAsync<MemberDetailDto>($"/api/web/admin/members/{firstId}")).Role);

        // Once the other Administrator is active again, both changes become possible.
        await first.ExpectStatusAsync(HttpMethod.Delete, $"/api/web/admin/members/{secondId}/suspension", null, HttpStatusCode.OK);
        await second.SignInAsync("vale");
        Assert.Null((await first.GetAsync<DeletionPreviewDto>("/api/web/account/deletion")).Blocked);
        Assert.Equal("moderator", (await first.ChangeRoleAsync(firstId, "moderator")).Role);
        // The demoted member loses administration at the next request.
        await first.ExpectStatusAsync(HttpMethod.Get, "/api/web/admin/members", null, HttpStatusCode.Forbidden);
        Assert.Equal("last_administrator", (await second.FailAsync(HttpMethod.Put, $"/api/web/admin/members/{secondId}/role",
            new { role = "reader" }, HttpStatusCode.Conflict)).Code);
        Assert.Equal(1, await ActiveAdministratorsAsync(share));
    }

    [Fact]
    [Trait("Case", "M2-04")]
    public async Task A_sole_Administrator_reviews_another_members_proposal_but_not_their_own_queued_work()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        // Without direct publication the Administrator's own work waits in the queue like everyone else's.
        await admin.UpdateSettingsAsync(new JsonObject { ["contributions.direct_publication"] = false });
        var cass = await share.AddMemberAsync(admin, "contributor", "cass");

        var own = await admin.PreviewAndSubmitAsync(await admin.CreateDraftAsync(CatalogScenario.NewVideo("Harbor Lights")));
        var theirs = await cass.PreviewAndSubmitAsync(await cass.CreateDraftAsync(CatalogScenario.NewVideo("Quiet Fields")));
        Assert.Equal("submitted", own.Outcome);

        var detail = await admin.GetAsync<ReviewDetailDto>($"/api/web/review/submissions/{own.SubmissionId}");
        Assert.False(detail.CanDecide);
        var refused = await admin.FailAsync(HttpMethod.Post, $"/api/web/review/submissions/{own.SubmissionId}/approve",
            new { revision = 1 }, HttpStatusCode.Forbidden);
        Assert.Equal("own_submission", refused.Code);

        var approved = await admin.ApproveAsync(theirs.SubmissionId!.Value, 1);
        Assert.Equal("approved", approved.Status);
        var mine = await admin.GetAsync<SubmissionListDto>("/api/web/contributions/submissions");
        Assert.Equal("pending", Assert.Single(mine.Items).Status);
    }
}
