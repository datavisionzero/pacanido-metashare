using System.Net;
using System.Net.Http.Headers;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

public sealed class ApiKeyTests(PostgresFixture postgres)
{
    private static async Task<HttpStatusCode> DiscoverAsync(TestShare share, string key)
    {
        using var api = share.NewApiClient(key);
        using var response = await api.GetAsync("v1/capabilities");
        return response.StatusCode;
    }

    [Fact]
    public async Task Revoked_keys_stop_working_at_once_without_affecting_others()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        var first = await reader.CreateApiKeyAsync("Laptop");
        var second = await reader.CreateApiKeyAsync("Server");
        Assert.Equal(HttpStatusCode.OK, await DiscoverAsync(share, first.Secret));

        using (var revoke = await reader.SendAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{first.Key.Id}"))
        {
            await MemberClient.Expect(revoke, HttpStatusCode.NoContent);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await DiscoverAsync(share, first.Secret));
        Assert.Equal(HttpStatusCode.OK, await DiscoverAsync(share, second.Secret));
        var keys = await reader.GetAsync<ApiKeyListDto>("/api/web/account/api-keys");
        Assert.Equal("revoked", keys.Items.Single(k => k.Id == first.Key.Id).Status);

        // Members can revoke only their own keys.
        Assert.Equal("api_key_not_found", (await admin.FailAsync(HttpMethod.Delete, $"/api/web/account/api-keys/{second.Key.Id}", null,
            HttpStatusCode.NotFound)).Code);
    }

    [Fact]
    public async Task Expired_keys_stop_working()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var created = await admin.PostAsync<CreatedApiKeyDto>("/api/web/account/api-keys",
            new { name = "Short lived", expiresAt = share.Clock.GetUtcNow().AddDays(1) });
        Assert.Equal(HttpStatusCode.OK, await DiscoverAsync(share, created.Secret));
        share.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await DiscoverAsync(share, created.Secret));
        Assert.Equal("expired", (await admin.GetAsync<ApiKeyListDto>("/api/web/account/api-keys")).Items.Single().Status);
    }

    [Fact]
    public async Task Discovery_requires_the_read_permission()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var reader = await share.AddMemberAsync(admin, "reader", "rhea");
        var confirmOnly = await reader.CreateApiKeyAsync("Confirm only", "confirm");
        using var api = share.NewApiClient(confirmOnly.Secret);
        using var response = await api.GetAsync("v1/capabilities");
        Assert.Equal("insufficient_scope", (await MemberClient.ReadError(response, HttpStatusCode.Forbidden)).Code);
    }

    [Fact]
    public async Task Keys_never_open_the_web_api()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var key = await admin.CreateApiKeyAsync("Everything", "read", "confirm", "contribute", "manage_submissions");
        using var client = share.NewMember().Http;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/web/admin/invitations");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Secret);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Key_input_is_validated()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var fields = (await admin.FailAsync(HttpMethod.Post, "/api/web/account/api-keys",
            new { name = new string('k', 101), permissions = new[] { "read", "admin" }, expiresAt = share.Clock.GetUtcNow().AddMinutes(-1) },
            HttpStatusCode.UnprocessableEntity)).Fields!;
        Assert.Contains(fields, f => f is { Field: "name", Code: "length" });
        Assert.Contains(fields, f => f is { Field: "permissions", Code: "invalid_permission" });
        Assert.Contains(fields, f => f is { Field: "expiresAt", Code: "in_past" });

        var contributor = await share.AddMemberAsync(admin, "contributor", "carla");
        var editorKey = await contributor.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions");
        Assert.Equal(["read", "contribute", "manage_submissions"], editorKey.Key.Permissions);
    }
}

public sealed class InvitationTests(PostgresFixture postgres)
{
    private static object Registration(string token, string username, string? password = null) => new
    {
        invitationToken = token,
        username,
        password = password ?? TestShare.PasswordFor(username),
    };

    [Fact]
    public async Task Revoked_and_expired_invitations_cannot_be_redeemed()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var revoked = await admin.InviteAsync("reader");
        var expiring = await admin.InviteAsync("contributor", validDays: 1);
        var redeemed = await admin.InviteAsync("trusted_contributor");
        await share.RegisterAsync(redeemed.Token, "tara");

        using (var response = await admin.SendAsync(HttpMethod.Post, $"/api/web/admin/invitations/{revoked.Id}/revoke"))
        {
            await MemberClient.Expect(response, HttpStatusCode.NoContent);
        }
        share.Clock.Advance(TimeSpan.FromDays(1));

        var visitor = share.NewMember();
        Assert.Equal("invitation_unavailable", (await visitor.FailAsync(HttpMethod.Post, "/api/web/registration",
            Registration(revoked.Token, "late1"), HttpStatusCode.NotFound)).Code);
        Assert.Equal("invitation_unavailable", (await visitor.FailAsync(HttpMethod.Post, "/api/web/registration",
            Registration(expiring.Token, "late2"), HttpStatusCode.NotFound)).Code);

        var list = await admin.GetAsync<InvitationListDto>("/api/web/admin/invitations");
        Assert.Equal("revoked", list.Items.Single(i => i.Id == revoked.Id).Status);
        Assert.Equal("expired", list.Items.Single(i => i.Id == expiring.Id).Status);
        Assert.Equal("redeemed", list.Items.Single(i => i.Id == redeemed.Id).Status);

        Assert.Equal("invitation_not_pending", (await admin.FailAsync(HttpMethod.Post, $"/api/web/admin/invitations/{redeemed.Id}/revoke",
            null, HttpStatusCode.Conflict)).Code);
        Assert.Equal("invitation_not_found", (await admin.FailAsync(HttpMethod.Post, $"/api/web/admin/invitations/{Guid.NewGuid()}/revoke",
            null, HttpStatusCode.NotFound)).Code);
    }

    [Fact]
    public async Task Invitations_offer_only_the_three_invitable_roles()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        foreach (var role in new[] { "moderator", "administrator", "owner" })
        {
            Assert.Equal("role", (await admin.FailAsync(HttpMethod.Post, "/api/web/admin/invitations", new { role },
                HttpStatusCode.UnprocessableEntity)).Fields![0].Field);
        }
        Assert.Equal("validDays", (await admin.FailAsync(HttpMethod.Post, "/api/web/admin/invitations",
            new { role = "reader", validDays = 0 }, HttpStatusCode.UnprocessableEntity)).Fields![0].Field);
        var trusted = await admin.InviteAsync("trusted_contributor", validDays: 30);
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30), trusted.ExpiresAt);
    }

    [Fact]
    public async Task Registration_validates_passwords_and_unique_usernames()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var invitation = await admin.InviteAsync("reader");
        var visitor = share.NewMember();

        var weak = await visitor.FailAsync(HttpMethod.Post, "/api/web/registration",
            Registration(invitation.Token, "newbie", "1234567890"), HttpStatusCode.UnprocessableEntity);
        Assert.Contains(weak.Fields!, f => f is { Field: "password", Code: "common_password" });

        var taken = await visitor.FailAsync(HttpMethod.Post, "/api/web/registration",
            Registration(invitation.Token, ShareScenario.AdministratorName.ToUpperInvariant()), HttpStatusCode.Conflict);
        Assert.Equal("username_taken", taken.Code);

        // Neither failure consumed the invitation.
        var member = await share.RegisterAsync(invitation.Token, "newbie");
        Assert.Equal("reader", member.Session!.Member.Role);
    }
}
