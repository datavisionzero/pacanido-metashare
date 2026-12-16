using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Cli;
using Metashare.Server.Features.Members;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Membership and security rules that had no dedicated test: the per-account limit on password recovery emails, the
/// per-address registration limit, the Administrator notice of a console recovery without credentials, and the daily
/// API limit default of every role.
/// </summary>
public sealed class MembershipLimitTests(PostgresFixture postgres)
{
    private static async Task<HttpResponseMessage> PostFromAsync(TestShare share, string address, string path, object body)
    {
        using var client = share.NewMember();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(ClientAddressStartupFilter.Header, address);
        return await client.Http.SendAsync(request);
    }

    [Fact]
    [Trait("Case", "M2-03")]
    public async Task An_account_receives_at_most_three_recovery_emails_an_hour_and_the_answer_stays_the_same()
    {
        var mail = new RecordingEmailTransport();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services =>
            {
                mail.Install(services);
                ClientAddressStartupFilter.Install(services);
            },
        });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        await rhea.VerifyOwnEmailAsync(mail, "rhea@example.org");
        int Links() => mail.Messages.Count(m => m.To == "rhea@example.org" && m.Subject == "Reset your password");

        // Five requests from five addresses, so the per-address limit never applies. Every answer is identical.
        for (var i = 0; i < 5; i++)
        {
            using var response = await PostFromAsync(share, $"192.0.2.{30 + i}", "/api/web/password-recovery/email", new { username = "rhea" });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.Equal("""{"accepted":true}""", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal(3, Links());

        // After an hour the account receives a link again.
        share.Clock.Advance(TimeSpan.FromMinutes(61));
        using (var later = await PostFromAsync(share, "192.0.2.40", "/api/web/password-recovery/email", new { username = "rhea" }))
        {
            Assert.Equal(HttpStatusCode.Accepted, later.StatusCode);
        }
        Assert.Equal(4, Links());
    }

    [Fact]
    [Trait("Case", "M2-01")]
    public async Task Registration_allows_ten_attempts_an_hour_from_one_address()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });
        var admin = await share.CompleteSetupAsync();
        await admin.UpdateSettingsAsync(new JsonObject { ["registration.mode"] = "open" });
        object Join(string username, string? password = null) => new { username, password = password ?? TestShare.PasswordFor(username) };

        // Every attempt counts, the rejected ones as well as the accepted.
        for (var i = 0; i < 9; i++)
        {
            using var rejected = await PostFromAsync(share, "192.0.2.50", "/api/web/registration", Join($"joiner{i}", "short"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        }
        using (var tenth = await PostFromAsync(share, "192.0.2.50", "/api/web/registration", Join("tenth")))
        {
            Assert.True(tenth.IsSuccessStatusCode, tenth.StatusCode.ToString());
        }
        using (var refused = await PostFromAsync(share, "192.0.2.50", "/api/web/registration", Join("eleventh")))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
            Assert.NotNull(refused.Headers.RetryAfter);
        }
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT count(*) FROM members WHERE username = 'eleventh'"));

        // Another address registers at once, and the first one again after an hour.
        using (var other = await PostFromAsync(share, "198.51.100.50", "/api/web/registration", Join("otheraddress")))
        {
            Assert.True(other.IsSuccessStatusCode, other.StatusCode.ToString());
        }
        share.Clock.Advance(TimeSpan.FromMinutes(61));
        using (var later = await PostFromAsync(share, "192.0.2.50", "/api/web/registration", Join("eleventh")))
        {
            Assert.True(later.IsSuccessStatusCode, later.StatusCode.ToString());
        }
    }

    [Fact]
    [Trait("Case", "M6-02")]
    public async Task The_notice_of_a_console_recovery_carries_no_credentials()
    {
        const string NewPassword = "a console recovery passphrase";
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var vale = await share.AddMemberAsync(admin, "trusted_contributor", "vale");
        await admin.ChangeRoleAsync(await admin.MemberIdAsync("vale"), "administrator");

        var run = await share.RunCliAsync(["admin", "recover", "--username", ShareScenario.AdministratorName, "--password-file", "-", "--json"], NewPassword);
        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.DoesNotContain(NewPassword, run.Out + run.Error, StringComparison.Ordinal);

        await vale.SignInAsync("vale");
        var notice = Assert.Single(await vale.NoticesAsync(MemberNotices.AdministratorRecovered));
        var text = notice.ToJsonString();
        Assert.DoesNotContain(NewPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain("password\"", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("code\"", text, StringComparison.OrdinalIgnoreCase);
        // Nothing stores the password in readable form: not the notice, not the audit entry, not any other row.
        var tables = await StateInspection.DumpTablesAsync(share.Database);
        Assert.DoesNotContain(tables, t => t.Value.Contains(NewPassword, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Case", "M4-03")]
    public async Task Every_role_starts_with_a_daily_limit_of_10000_requests()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var members = new List<MemberClient>
        {
            await share.AddMemberAsync(admin, "reader", "rhea"),
            await share.AddMemberAsync(admin, "contributor", "carla"),
            await share.AddMemberAsync(admin, "trusted_contributor", "tove"),
            await share.AddModeratorAsync(admin, "mona"),
            admin,
        };
        foreach (var member in members)
        {
            var usage = await member.GetAsync<JsonObject>("/api/web/account/api-usage");
            Assert.Equal((10_000, 0), (usage["limit"]!.GetValue<int>(), usage["used"]!.GetValue<int>()));
        }
    }
}
