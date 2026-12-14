using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

public sealed class SessionTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Session_cookie_is_host_only_http_only_and_secure()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var cookie = Assert.Single(admin.Cookies.GetCookies(TestShare.BaseAddress));
        Assert.Equal("__Host-metashare_session", cookie.Name);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal("/", cookie.Path);
    }

    [Fact]
    public async Task Unsafe_web_requests_need_the_forgery_token()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        admin.SendCsrfToken = false;
        Assert.Equal("csrf_token_invalid", (await admin.FailAsync(HttpMethod.Post, "/api/web/admin/invitations",
            new { role = "reader" }, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("csrf_token_invalid", (await admin.FailAsync(HttpMethod.Delete, "/api/web/session", null, HttpStatusCode.Forbidden)).Code);
        admin.SendCsrfToken = true;
        await admin.InviteAsync("reader");
    }

    [Fact]
    public async Task Wrong_credentials_fail_without_revealing_which_part_was_wrong()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await share.CompleteSetupAsync();
        var visitor = share.NewMember();
        var wrongPassword = await visitor.FailAsync(HttpMethod.Post, "/api/web/session",
            new { username = ShareScenario.AdministratorName, password = "not the right passphrase" }, HttpStatusCode.Unauthorized);
        var unknownUser = await visitor.FailAsync(HttpMethod.Post, "/api/web/session",
            new { username = "nobody", password = "not the right passphrase" }, HttpStatusCode.Unauthorized);
        Assert.Equal(wrongPassword, unknownUser);
        Assert.Equal("invalid_credentials", wrongPassword.Code);
        Assert.Equal("administrator", (await visitor.SignInAsync(ShareScenario.AdministratorName.ToUpperInvariant(),
            TestShare.PasswordFor(ShareScenario.AdministratorName))).Member.Role);
    }

    [Fact]
    public async Task Sessions_slide_with_activity_and_expire_after_30_idle_days()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        share.Clock.Advance(TimeSpan.FromDays(29));
        Assert.NotNull((await admin.RefreshAsync()).Session);
        share.Clock.Advance(TimeSpan.FromDays(29));
        Assert.NotNull((await admin.RefreshAsync()).Session);

        share.Clock.Advance(TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1));
        Assert.Null((await admin.RefreshAsync()).Session);
        Assert.Equal("authentication_required", (await admin.FailAsync(HttpMethod.Get, "/api/web/account/api-keys", null, HttpStatusCode.Unauthorized)).Code);
    }

    [Fact]
    public async Task Sign_out_ends_the_session_on_the_server()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var stolen = admin.Cookies.GetCookies(TestShare.BaseAddress).Single();
        await admin.SignOutAsync();

        var replay = share.NewMember();
        replay.Cookies.Add(TestShare.BaseAddress, new Cookie(stolen.Name, stolen.Value, "/") { Secure = true });
        Assert.Null((await replay.RefreshAsync()).Session);
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM sessions"));
    }

    [Fact]
    public async Task Sign_in_is_throttled_after_repeated_failures()
    {
        await using var share = await TestShare.StartAsync(postgres);
        await share.CompleteSetupAsync();
        var attacker = share.NewMember();
        for (var i = 0; i < 5; i++)
        {
            await attacker.FailAsync(HttpMethod.Post, "/api/web/session",
                new { username = ShareScenario.AdministratorName, password = $"guess number {i} here" }, HttpStatusCode.Unauthorized);
        }
        using (var blocked = await attacker.SendAsync(HttpMethod.Post, "/api/web/session",
            new { username = ShareScenario.AdministratorName, password = TestShare.PasswordFor(ShareScenario.AdministratorName) }))
        {
            Assert.Equal("too_many_attempts", (await MemberClient.ReadError(blocked, HttpStatusCode.TooManyRequests)).Code);
            Assert.True(blocked.Headers.RetryAfter!.Delta > TimeSpan.Zero);
        }

        share.Clock.Advance(TimeSpan.FromMinutes(15));
        await attacker.SignInAsync(ShareScenario.AdministratorName);
    }
}
