using System.Net;
using System.Text;
using Metashare.Core.ApiKeys;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M1-08 for credentials outside lookups: passwords, personal recovery codes, password reset and invitation tokens,
/// session cookies, and API keys on the Contribution API, the Metadata Source API, and image upload. Each is used
/// successfully, wrongly, again after use, and inside malformed or oversized bodies, and none may appear in the server
/// log at any level (including exception traces), in any exception raised in the process, in error responses, in the
/// tables, or in the caches. Every value is generated for this run, because the exception capture sees the whole process.
/// </summary>
public sealed class M1CredentialPrivacyTests(PostgresFixture postgres)
{
    [Fact]
    [Trait("Case", "M1-08")]
    public async Task Passwords_recovery_codes_tokens_sessions_and_api_keys_leave_no_trace_on_success_refusal_or_malformed_input()
    {
        var logs = new LogCapture();
        var mail = new RecordingEmailTransport();
        using var exceptions = new ExceptionCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions
        {
            ConfigureServices = services =>
            {
                logs.Install(services);
                mail.Install(services);
            },
        });
        var admin = await share.CompleteSetupAsync();
        await admin.EnableTestedEmailAsync();
        var run = Guid.NewGuid().ToString("N")[..12];
        var check = new PrivacyCheck();
        var refusals = new List<string>();

        // An invitation token: inspected malformed and wrong, then redeemed, then reused.
        var invitation = await admin.InviteAsync("contributor");
        check.Value("invitation token", invitation.Token);
        await RefuseRawAsync(share, "/api/web/invitations/inspect", $"{{\"token\":\"{invitation.Token}\"", refusals);
        await RefuseRawAsync(share, "/api/web/invitations/inspect", $"{{\"token\":[\"{invitation.Token}\"]}}", refusals);
        var rhea = await share.RegisterAsync(invitation.Token, "rhea");
        await RefuseRawAsync(share, "/api/web/registration",
            $"{{\"invitationToken\":\"{invitation.Token}\",\"username\":\"rhea2\",\"password\":\"{TestShare.PasswordFor("rhea2")}\"}}", refusals);

        // Passwords: a change, a correct and a wrong sign-in, and malformed sign-in bodies that carry the password.
        var password = $"rhea's passphrase for run {run}";
        var wrongPassword = $"not rhea's passphrase {run}";
        check.Value("password", password).Value("wrong password", wrongPassword);
        using (var change = await rhea.SendAsync(HttpMethod.Put, "/api/web/account/password",
            new { currentPassword = TestShare.PasswordFor("rhea"), newPassword = password }))
        {
            await SucceededAsync(change);
        }
        var browser = share.NewMember();
        var session = await browser.SignInAsync("rhea", password);
        check.Value("forgery token", session.CsrfToken);
        foreach (var cookie in browser.Cookies.GetCookies(TestShare.BaseAddress).Where(c => c.Value.Length >= PrivacyCheck.MinimumLength))
        {
            check.Value($"cookie {cookie.Name}", cookie.Value);
        }
        refusals.Add((await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/session",
            new { username = "rhea", password = wrongPassword }, HttpStatusCode.Unauthorized)).Message);
        foreach (var body in new[]
        {
            $"{{\"username\":\"rhea\",\"password\":\"{password}\"",
            $"{{\"username\":\"rhea\",\"password\":[\"{password}\"]}}",
            $"{{\"username\":\"rhea\",\"password\":{{\"value\":\"{password}\"}}}}",
            $"\"{password}\"",
        })
        {
            await RefuseRawAsync(share, "/api/web/session", body, refusals);
        }

        // Personal recovery codes: generated, redeemed malformed, wrongly, once, and again.
        var codes = (await browser.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = password })).RecoveryCodes;
        for (var i = 0; i < 2; i++)
        {
            check.Value($"recovery code #{i + 1}", codes[i]);
        }
        var recoveredPassword = $"recovered passphrase {run}";
        check.Value("password set by recovery", recoveredPassword);
        await RefuseRawAsync(share, "/api/web/password-recovery/code",
            $"{{\"username\":\"rhea\",\"code\":\"{codes[0]}\",\"newPassword\":\"{recoveredPassword}\"", refusals);
        await RefuseRawAsync(share, "/api/web/password-recovery/code",
            $"{{\"username\":\"rhea\",\"code\":[\"{codes[0]}\"],\"newPassword\":\"{recoveredPassword}\"}}", refusals);
        refusals.Add((await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "nobody", code = codes[1], newPassword = recoveredPassword }, HttpStatusCode.UnprocessableEntity)).Message);
        using (var redeemed = await share.NewMember().SendAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = codes[0], newPassword = recoveredPassword }))
        {
            await SucceededAsync(redeemed);
        }
        refusals.Add((await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/password-recovery/code",
            new { username = "rhea", code = codes[0], newPassword = recoveredPassword }, HttpStatusCode.UnprocessableEntity)).Message);

        // A password reset token from email: redeemed malformed, once, and again.
        rhea = share.NewMember();
        await rhea.SignInAsync("rhea", recoveredPassword);
        using (var email = await rhea.SendAsync(HttpMethod.Put, "/api/web/account/email", new { email = "rhea@example.org", currentPassword = recoveredPassword }))
        {
            await SucceededAsync(email);
        }
        var verification = mail.LastToken("rhea@example.org", "verify-email");
        check.Value("email verification token", verification);
        await RefuseRawAsync(share, "/api/web/account/email/verify", $"{{\"token\":\"{verification}\"", refusals, rhea);
        using (var verified = await rhea.SendAsync(HttpMethod.Post, "/api/web/account/email/verify", new { token = verification }))
        {
            await SucceededAsync(verified);
        }
        using (var requested = await share.NewMember().SendAsync(HttpMethod.Post, "/api/web/password-recovery/email", new { username = "rhea" }))
        {
            await SucceededAsync(requested);
        }
        var reset = mail.LastToken("rhea@example.org", "reset-password");
        var resetPassword = $"reset passphrase {run}";
        check.Value("password reset token", reset).Value("password set by reset", resetPassword);
        await RefuseRawAsync(share, "/api/web/password-recovery/email/reset", $"{{\"token\":\"{reset}\",\"newPassword\":\"{resetPassword}\"", refusals);
        await RefuseRawAsync(share, "/api/web/password-recovery/email/reset", $"{{\"token\":{{\"t\":\"{reset}\"}},\"newPassword\":\"{resetPassword}\"}}", refusals);
        using (var redeemed = await share.NewMember().SendAsync(HttpMethod.Post, "/api/web/password-recovery/email/reset", new { token = reset, newPassword = resetPassword }))
        {
            await SucceededAsync(redeemed);
        }
        refusals.Add((await share.NewMember().FailAsync(HttpMethod.Post, "/api/web/password-recovery/email/reset",
            new { token = reset, newPassword = resetPassword }, HttpStatusCode.NotFound)).Message);

        // API keys on both bearer APIs and image upload: valid, wrong secret, malformed header, malformed and oversized
        // bodies. The Contributor's key carries every permission a Contributor may select.
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var key = (await carla.CreateApiKeyAsync("Everything", "read", "confirm", "contribute", "manage_submissions")).Secret;
        Assert.True(ApiKeyToken.TryParse(key, out var token));
        var wrongKey = $"{ApiKeyToken.Prefix}{token.KeyId}_{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24))}";
        Assert.True(ApiKeyToken.TryParse(wrongKey, out var wrongToken));
        check.Value("full key", key).Value("key secret", token.Secret).Value("wrong key", wrongKey).Value("wrong key secret", wrongToken.Secret);

        using (var api = share.NewApiClient(key))
        {
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("contributions/v1/capabilities")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("v1/capabilities")).StatusCode);
            foreach (var (path, body) in new[]
            {
                ("contributions/v1/proposals/validate", $"{{\"items\":[{{\"ref\":\"{key}\""),
                ("contributions/v1/proposals/validate", $"{{\"items\":{{\"ref\":\"{token.Secret}\"}}}}"),
                ("contributions/v1/drafts", $"{{\"items\":[{{\"ref\":\"a\",\"type\":[\"{token.Secret}\"]}}]}}"),
                ("contributions/v1/proposals", $"{{\"items\":[]{new string(' ', 300 * 1024)}{token.Secret}}}"),
                ("v1/lookup", $"{{\"hashes\":{{\"oshash\":\"{token.Secret}\"}}}}"),
                ("v1/catalog", $"{{\"collection\":\"videos\",\"cursor\":\"{token.Secret}\"}}"),
            })
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
                using var response = await api.SendAsync(request);
                Assert.True((int)response.StatusCode is >= 400 and < 500, $"{path} answered {(int)response.StatusCode} to a malformed body.");
                refusals.Add(await response.Content.ReadAsStringAsync());
            }
            using var image = new ByteArrayContent(Encoding.UTF8.GetBytes($"not an image {token.Secret}"));
            image.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            using var upload = new HttpRequestMessage(HttpMethod.Post, "contributions/v1/images?purpose=video") { Content = image };
            upload.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var uploaded = await api.SendAsync(upload);
            Assert.True((int)uploaded.StatusCode is >= 400 and < 600, $"An invalid image upload answered {(int)uploaded.StatusCode}.");
            refusals.Add(await uploaded.Content.ReadAsStringAsync());
        }
        foreach (var header in new[] { $"Bearer {wrongKey}", $"Bearer {key}x", $"Bearer {key}{new string('A', 300)}", $"Basic {key}", key })
        {
            foreach (var path in new[] { "contributions/v1/capabilities", "v1/capabilities", "contributions/v1/images?purpose=video" })
            {
                using var anonymous = share.NewApiClient(null);
                using var request = new HttpRequestMessage(path.Contains("images", StringComparison.Ordinal) ? HttpMethod.Post : HttpMethod.Get, path);
                request.Headers.TryAddWithoutValidation("Authorization", header);
                using var response = await anonymous.SendAsync(request);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                refusals.Add(await response.Content.ReadAsStringAsync());
            }
        }

        var tables = await StateInspection.DumpTablesAsync(share.Database);
        check
            .Log("server log with exception traces", logs)
            .Surface("exceptions raised in the process", exceptions.Text)
            .Surface("caches", string.Join('\n', StateInspection.CacheKeys(share.Services)))
            .Surface("error responses", string.Join('\n', refusals))
            .Surfaces(tables.Select(t => KeyValuePair.Create($"table {t.Key}", t.Value)))
            .AssertAbsent();

        // The capture saw the requests and their database work, so the absence above is meaningful.
        foreach (var route in new[] { "/api/web/session", "/api/web/password-recovery/code", "/api/web/password-recovery/email/reset", "/api/contributions/v1/capabilities" })
        {
            Assert.Contains(route, logs.Text, StringComparison.Ordinal);
        }
        Assert.Contains("Microsoft.EntityFrameworkCore.Database.Command", logs.Text, StringComparison.Ordinal);
        Assert.Contains("api_keys", logs.Text, StringComparison.Ordinal);
        Assert.Contains("audit_log", tables.Keys);
    }

    private static async Task SucceededAsync(HttpResponseMessage response) =>
        Assert.True(response.IsSuccessStatusCode,
            $"{response.RequestMessage?.RequestUri?.AbsolutePath} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

    /// <summary>Posts a raw body that the server must refuse with 400 or 422, and keeps the answer.</summary>
    private static async Task RefuseRawAsync(TestShare share, string path, string body, List<string> refusals, MemberClient? member = null)
    {
        var client = member ?? share.NewMember();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.Http.PostAsync(path, content);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound,
            $"{path} answered {(int)response.StatusCode} to a malformed body.");
        refusals.Add(text);
        if (member is null)
        {
            client.Dispose();
        }
    }
}
