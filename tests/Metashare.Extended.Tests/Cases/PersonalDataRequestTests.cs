using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Vision, privacy: members have no self-service export, so the deployment guide describes how an operator answers a
/// member's request for their personal data. This runs the guide's query word for word against a share and checks that
/// it returns the member's rows, leaves secrets out, hides an Administrator's address, and refuses a deleted account.
/// </summary>
public sealed partial class PersonalDataRequestTests(PostgresFixture postgres)
{
    private const string MemberAddress = "203.0.113.61";
    private const string AdministratorAddress = "192.0.2.62";
    private const string StrangerAddress = "198.51.100.63";

    [Fact]
    [Trait("Case", "M2-07")]
    public async Task The_guide_query_returns_the_members_data_without_secrets_or_other_peoples_addresses()
    {
        var query = GuideQuery();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var dana = await share.AddMemberAsync(admin, "contributor", "dana");
        carla.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, MemberAddress);
        admin.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, AdministratorAddress);

        await carla.PostAsync<JsonObject>("/api/web/saved-searches", new { name = "Harbor films", collection = "videos", parameters = new { } });
        await dana.PostAsync<JsonObject>("/api/web/saved-searches", new { name = "Quay films", collection = "videos", parameters = new { } });
        await carla.CreateApiKeyAsync("Library", "read");
        using (var changed = await carla.SendAsync(HttpMethod.Put, "/api/web/account/password",
            new { currentPassword = TestShare.PasswordFor("carla"), newPassword = "carla has a new passphrase" }))
        {
            Assert.True(changed.IsSuccessStatusCode, changed.StatusCode.ToString());
        }
        // An Administrator acts on the account from their own address.
        var carlaId = await admin.MemberIdAsync("carla");
        await admin.ChangeRoleAsync(carlaId, "trusted_contributor");
        await admin.PostAsync<JsonObject>($"/api/web/admin/members/{carlaId}/recovery-code", new { identityVerified = true });
        // Someone else tries Carla's username with a wrong password. The entry names her account but has no actor, and the
        // address belongs to whoever tried, not to Carla.
        using (var stranger = share.NewMember())
        {
            stranger.Http.DefaultRequestHeaders.Add(ClientAddressStartupFilter.Header, StrangerAddress);
            using var failed = await stranger.Http.PostAsJsonAsync("/api/web/session", new { username = "carla", password = "not her passphrase" });
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, failed.StatusCode);
        }
        var recorded = await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            $"SELECT count(*) FROM audit_log WHERE action = 'session.sign_in_failed' AND subject_id = '{carlaId}' AND host(client_address) = '{StrangerAddress}'");
        Assert.Equal(1, recorded);

        var (exit, output, errors) = await postgres.RunPsqlAsync(share.Database, query, ("username", "carla"));
        Assert.True(exit == 0, errors);
        Assert.Contains("members.id", output, StringComparison.Ordinal);
        Assert.Contains("\"username\": \"carla\"", output, StringComparison.Ordinal);
        Assert.Contains("Harbor films", output, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"Library\"", output, StringComparison.Ordinal);
        Assert.Contains("password.changed", output, StringComparison.Ordinal);
        Assert.Contains("member.role_changed", output, StringComparison.Ordinal);
        Assert.Contains("password.recovery_code_issued", output, StringComparison.Ordinal);
        Assert.Contains(MemberAddress, output, StringComparison.Ordinal);
        // Another member's data, an Administrator's address, and stored secrets stay out.
        Assert.DoesNotContain("Quay films", output, StringComparison.Ordinal);
        Assert.DoesNotContain(AdministratorAddress, output, StringComparison.Ordinal);
        Assert.Contains("session.sign_in_failed", output, StringComparison.Ordinal);
        Assert.DoesNotContain(StrangerAddress, output, StringComparison.Ordinal);
        Assert.DoesNotMatch(SecretKey(), output);

        // A deleted account holds no personal data any more, and an unknown username finds nothing.
        await dana.RequestDeletionAsync();
        share.Clock.Advance(TimeSpan.FromDays(15));
        await share.RunDueActionsAsync();
        foreach (var username in new[] { "dana", "Deleted User", "nobody" })
        {
            (exit, output, errors) = await postgres.RunPsqlAsync(share.Database, query, ("username", username));
            Assert.True(exit == 0, errors);
            Assert.Equal("No such member.", output.Trim());
        }
    }

    /// <summary>The SQL block that follows the <c>data-request-query</c> marker in the deployment guide.</summary>
    private static string GuideQuery()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "Deployment.md"));
        var match = Regex.Match(guide, @"<!-- data-request-query -->\s*```sql\n(?<sql>.*?)\n```", RegexOptions.Singleline);
        Assert.True(match.Success, "The deployment guide has no data-request-query block.");
        return match.Groups["sql"].Value + "\n";
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Vision.md")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex("\"[a-z_]*(_hash|_hashes|password[a-z_]*|secret[a-z_]*|token[a-z_]*|_protected)\":")]
    private static partial Regex SecretKey();
}
