using System.Net;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>M1-02: invitations for a Contributor and a Reader, and the Reader's Read key for discovery.</summary>
public sealed class M1MembershipTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M1-02")]
    public async Task Invited_members_redeem_their_roles_once_and_a_reader_key_can_call_discovery()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        var contributorInvitation = await admin.InviteAsync("contributor");
        var readerInvitation = await admin.InviteAsync("reader");
        Assert.StartsWith("https://share.test/join#", contributorInvitation.Link, StringComparison.Ordinal);
        Assert.Equal(TestShare.Epoch.AddDays(7), readerInvitation.ExpiresAt);
        Assert.NotEqual(contributorInvitation.Token, readerInvitation.Token);

        var visitor = share.NewMember();
        var preview = await visitor.PostAsync<InvitationPreviewDto>("/api/web/invitations/inspect", new { token = contributorInvitation.Token });
        Assert.Equal(new InvitationPreviewDto("contributor", contributorInvitation.ExpiresAt, false), preview);
        var pending = await admin.GetAsync<InvitationListDto>("/api/web/admin/invitations");
        Assert.Equal(["pending", "pending"], pending.Items.Select(i => i.Status));

        var contributor = await share.RegisterAsync(contributorInvitation.Token, "carla");
        var reader = await share.RegisterAsync(readerInvitation.Token, "rhea");
        Assert.Equal("contributor", contributor.Session!.Member.Role);
        Assert.Equal("reader", reader.Session!.Member.Role);
        Assert.Equal("reader", (await reader.RefreshAsync()).Session!.Member.Role);

        // Each link registers once.
        var replay = await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/registration", new
        {
            invitationToken = contributorInvitation.Token,
            username = "mallory",
            password = TestShare.PasswordFor("mallory"),
        }, HttpStatusCode.NotFound);
        Assert.Equal("invitation_unavailable", replay.Code);
        Assert.Equal("invitation_unavailable", (await visitor.FailAsync(HttpMethod.Post, "/api/web/invitations/inspect",
            new { token = readerInvitation.Token }, HttpStatusCode.NotFound)).Code);
        var redeemed = await admin.GetAsync<InvitationListDto>("/api/web/admin/invitations");
        Assert.All(redeemed.Items, i => Assert.Equal("redeemed", i.Status));
        Assert.Equal(["carla", "rhea"], redeemed.Items.Select(i => i.RedeemedBy).Order(StringComparer.Ordinal));
        Assert.Equal(3L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM members"));

        // Roles are enforced on the server: only Administrators issue invitations.
        Assert.Equal("forbidden", (await contributor.FailAsync(HttpMethod.Post, "/api/web/admin/invitations",
            new { role = "reader" }, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("forbidden", (await reader.FailAsync(HttpMethod.Get, "/api/web/admin/invitations", null, HttpStatusCode.Forbidden)).Code);

        // The Reader creates a named key with the default permission and sees the secret once.
        var created = await reader.CreateApiKeyAsync("Living room library");
        Assert.Equal(["read"], created.Key.Permissions);
        Assert.Equal("active", created.Key.Status);
        Assert.StartsWith("mshr_", created.Secret, StringComparison.Ordinal);
        using (var listResponse = await reader.Http.GetAsync("/api/web/account/api-keys"))
        {
            var raw = await listResponse.Content.ReadAsStringAsync();
            Assert.DoesNotContain(created.Secret, raw, StringComparison.Ordinal);
            // The secret part comes from the key parser: it is base64url and can itself contain or end with '_', so the text
            // after the last '_' would be a fragment or empty, and an empty string is contained in every response.
            Assert.True(Metashare.Core.ApiKeys.ApiKeyToken.TryParse(created.Secret, out var token));
            Assert.DoesNotContain(token.Secret, raw, StringComparison.Ordinal);
        }
        var keys = await reader.GetAsync<ApiKeyListDto>("/api/web/account/api-keys");
        Assert.Equal("https://share.test/api/", keys.ApiBaseUrl);
        Assert.Equal("Living room library", Assert.Single(keys.Items).Name);
        Assert.Null(keys.Items[0].LastUsedAt);
        Assert.Equal("permission_not_allowed", (await reader.FailAsync(HttpMethod.Post, "/api/web/account/api-keys",
            new { name = "Editor", permissions = new[] { "read", "contribute" } }, HttpStatusCode.UnprocessableEntity)).Fields![0].Code);

        // The key works for discovery.
        using (var api = share.NewApiClient(created.Secret))
        {
            var capabilities = await MemberClient.Read<CapabilitiesDto>(await api.GetAsync("v1/capabilities"));
            Assert.Equal("1", capabilities.ApiVersion);
            Assert.Equal(ShareScenario.ShareName, capabilities.Name);
            Assert.Equal("bearer", capabilities.Authentication);
            Assert.Equal(["*"], capabilities.Profiles);
            Assert.Equal(["oshash"], capabilities.HashAlgorithms);
            Assert.Contains("sync", capabilities.Capabilities);
            Assert.Contains("videoFetch", capabilities.Capabilities);
            Assert.Equal(["hashIndex"], capabilities.SyncCollections);
        }
        Assert.Equal(share.Clock.GetUtcNow(), (await reader.GetAsync<ApiKeyListDto>("/api/web/account/api-keys")).Items[0].LastUsedAt);

        // Anonymous and invalid keys fail.
        using (var anonymous = share.NewApiClient(null))
        using (var response = await anonymous.GetAsync("v1/capabilities"))
        {
            Assert.Equal("authentication_required", (await MemberClient.ReadError(response, HttpStatusCode.Unauthorized)).Code);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
        var tampered = created.Secret[..^4] + (created.Secret.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");
        using (var invalid = share.NewApiClient(tampered))
        using (var response = await invalid.GetAsync("v1/capabilities"))
        {
            Assert.Equal("invalid_api_key", (await MemberClient.ReadError(response, HttpStatusCode.Unauthorized)).Code);
        }
    }

    [Fact]
    [Trait("Case", "M1-02")]
    public async Task Concurrent_redemption_of_one_invitation_registers_one_account()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var invitation = await admin.InviteAsync("reader");

        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            using var browser = share.NewMember();
            using var response = await browser.SendAsync(HttpMethod.Post, "/api/web/registration", new
            {
                invitationToken = invitation.Token,
                username = $"racer{i}",
                password = TestShare.PasswordFor($"racer{i}"),
            });
            return response.StatusCode;
        }));

        Assert.Single(attempts, s => s == HttpStatusCode.Created);
        Assert.All(attempts.Where(s => s != HttpStatusCode.Created), s => Assert.Equal(HttpStatusCode.NotFound, s));
        Assert.Equal(2L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM members"));
        var item = Assert.Single((await admin.GetAsync<InvitationListDto>("/api/web/admin/invitations")).Items);
        Assert.Equal("redeemed", item.Status);
        Assert.StartsWith("racer", item.RedeemedBy, StringComparison.Ordinal);
    }
}
