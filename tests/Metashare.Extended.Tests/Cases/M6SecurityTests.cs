using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Metashare.Core.ApiKeys;
using Metashare.Extended.Tests.Infrastructure;
using Metashare.Server.Features.Access;
using Metashare.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// M6-03, the security baseline of a public share (vision: operating a public share; decision record 0031): unusually
/// rapid web writes, lookups, and uploads are throttled per member, a throttled lookup is a temporary failure and never
/// an unknown hash, recovery attempts are throttled, single-use codes work once under races, the session lasts across a
/// browser restart and ends after 30 idle days, disabling an account ends its sessions and keys on every entry point,
/// and one-time credentials are stored only as verifiers and never reach a log.
/// </summary>
public sealed class M6SecurityTests(PostgresFixture postgres, ObjectStorageFixture storage)
{
    private const string Identify = "/api/web/identify";
    private const string DisplayName = "/api/web/account/display-name";

    private static TestShareOptions Limited(Action<IServiceCollection>? configure = null) =>
        new() { MemberActionLimits = true, ConfigureServices = configure };

    private static async Task<(HttpStatusCode Status, ErrorDto? Error, TimeSpan? RetryAfter, string Body)> SendAsync(
        MemberClient member, HttpMethod method, string path, object? body)
    {
        using var response = await member.SendAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync();
        var error = response.IsSuccessStatusCode ? null : System.Text.Json.JsonSerializer.Deserialize<ErrorDto>(text, MemberClient.Json);
        return (response.StatusCode, error, response.Headers.RetryAfter?.Delta, text);
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task Rapid_web_writes_are_throttled_per_member_and_the_limit_is_separate_from_reads_other_members_and_the_api()
    {
        await using var share = await TestShare.StartAsync(postgres, Limited());
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rae = await share.AddMemberAsync(admin, "reader", "rae");
        var key = (await rhea.CreateApiKeyAsync("Library")).Secret;

        // Sixty changes in one minute pass (creating the key was the first); the next is refused with a wait and changes
        // nothing.
        for (var i = 1; i < MemberActionLimits.WritesPerMinute.Limit; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(rhea, HttpMethod.Put, DisplayName, new { displayName = $"Rhea {i}" })).Status);
        }
        var refused = await SendAsync(rhea, HttpMethod.Put, DisplayName, new { displayName = "Rhea too fast" });
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
        Assert.Equal(MemberActionThrottle.Code, refused.Error!.Code);
        Assert.InRange(refused.RetryAfter!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Assert.Contains("Too many changes", refused.Error.Message, StringComparison.Ordinal);
        Assert.Equal($"Rhea {MemberActionLimits.WritesPerMinute.Limit - 1}", (await rhea.RefreshAsync()).Session!.Member.DisplayName);

        // Reading, another member's changes, and the member's API key are unaffected.
        Assert.NotNull(await rhea.GetAsync<JsonObject>("/api/web/home"));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(rae, HttpMethod.Put, DisplayName, new { displayName = "Rae" })).Status);
        Assert.Equal(HttpStatusCode.OK, await share.KeyStatusAsync(key));

        // The window moves with the clock.
        share.Clock.Advance(MemberActionLimits.WritesPerMinute.Window);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(rhea, HttpMethod.Put, DisplayName, new { displayName = "Rhea later" })).Status);

        // The hourly rule bounds a steady pace just under the minute limit: 1,000 changes in an hour, then a wait of
        // more than a minute. The hour so far holds the first minute's sixty changes and the one after the window.
        var accepted = MemberActionLimits.WritesPerMinute.Limit + 1;
        (HttpStatusCode Status, ErrorDto? Error, TimeSpan? RetryAfter, string Body) last = default;
        while (true)
        {
            last = await SendAsync(rhea, HttpMethod.Put, DisplayName, new { displayName = $"Rhea {accepted}" });
            if (last.Status == HttpStatusCode.TooManyRequests)
            {
                if (last.RetryAfter > TimeSpan.FromMinutes(1))
                {
                    break;
                }
                share.Clock.Advance(MemberActionLimits.WritesPerMinute.Window);
                continue;
            }
            Assert.Equal(HttpStatusCode.OK, last.Status);
            accepted++;
            Assert.True(accepted <= MemberActionLimits.WritesPerHour.Limit, "The hourly limit did not hold.");
        }
        Assert.Equal(MemberActionLimits.WritesPerHour.Limit, accepted);
        Assert.Equal(MemberActionThrottle.Code, last.Error!.Code);

        // Signing out always works, also while throttled.
        await rhea.SignOutAsync();
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task A_throttled_web_lookup_is_a_temporary_failure_never_an_unknown_hash_and_counts_nowhere()
    {
        await using var share = await TestShare.StartAsync(postgres, Limited());
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" })))["v"];
        var known = HashScenario.Hash(700);
        await world.Cleo.AddVersionAsync(video, known);
        var key = (await world.Reader.CreateApiKeyAsync("Library")).Secret;
        const string Usage = "SELECT coalesce(string_agg(t::text, ';' ORDER BY t::text), '') FROM (SELECT * FROM api_usage_daily UNION ALL SELECT NULL, NULL, NULL, sum(source_requests), sum(hash_checks), sum(matches), sum(misses) FROM api_usage_totals_daily) t";
        var usageBefore = await DatabaseSnapshot.TakeAsync(share.Database, Usage);

        // Thirty checks in a minute answer; the next one, for a known hash, is refused as a temporary failure.
        for (var i = 0; i < MemberActionLimits.LookupsPerMinute.Limit; i++)
        {
            var miss = await world.Reader.PostAsync<JsonObject>(Identify, new { oshash = PacanidoFixture.NewUnknownOsHash() });
            Assert.Equal("no_match", miss["outcome"]!.GetValue<string>());
        }
        foreach (var hash in new[] { known, PacanidoFixture.NewUnknownOsHash() })
        {
            var throttled = await SendAsync(world.Reader, HttpMethod.Post, Identify, new { oshash = hash });
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.Status);
            Assert.Equal(MemberActionThrottle.LookupCode, throttled.Error!.Code);
            Assert.Contains("Nothing was decided about your file", throttled.Error.Message, StringComparison.Ordinal);
            Assert.InRange(throttled.RetryAfter!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
            Assert.DoesNotContain("outcome", throttled.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("no_match", throttled.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(hash, throttled.Body, StringComparison.Ordinal);
        }

        // Lookups are a kind of their own: changes, other members, and the Metadata Source API still work.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(world.Reader, HttpMethod.Put, DisplayName, new { displayName = "Reader" })).Status);
        Assert.Equal("match", (await world.Cleo.PostAsync<JsonObject>(Identify, new { oshash = known }))["outcome"]!.GetValue<string>());
        using (var api = share.NewApiClient(key))
        {
            Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, known)).Status);
        }

        // Web lookups, answered or throttled, never reach the usage statistics; only the one API lookup is there.
        var usageAfter = await DatabaseSnapshot.TakeAsync(share.Database, Usage);
        Assert.NotEqual(usageBefore, usageAfter);
        Assert.Equal(1L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT coalesce(sum(hash_checks), 0)::bigint FROM api_usage_daily"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT coalesce(sum(misses), 0)::bigint FROM api_usage_daily"));
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, "SELECT coalesce(sum(misses), 0)::bigint FROM api_usage_totals_daily"));

        // After the window the same check answers with the match.
        share.Clock.Advance(MemberActionLimits.LookupsPerMinute.Window);
        Assert.Equal("match", (await world.Reader.PostAsync<JsonObject>(Identify, new { oshash = known }))["outcome"]!.GetValue<string>());

        // A steady pace is bounded by the hourly rule. The hour so far holds the first minute's thirty and the match.
        var accepted = MemberActionLimits.LookupsPerMinute.Limit + 1;
        while (true)
        {
            var next = await SendAsync(world.Reader, HttpMethod.Post, Identify, new { oshash = PacanidoFixture.NewUnknownOsHash() });
            if (next.Status == HttpStatusCode.TooManyRequests)
            {
                Assert.Equal(MemberActionThrottle.LookupCode, next.Error!.Code);
                if (next.RetryAfter > TimeSpan.FromMinutes(1))
                {
                    break;
                }
                share.Clock.Advance(MemberActionLimits.LookupsPerMinute.Window);
                continue;
            }
            Assert.Equal(HttpStatusCode.OK, next.Status);
            accepted++;
            Assert.True(accepted <= MemberActionLimits.LookupsPerHour.Limit, "The hourly lookup limit did not hold.");
        }
        Assert.Equal(MemberActionLimits.LookupsPerHour.Limit, accepted);
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task Rapid_uploads_are_throttled_per_member_and_a_refused_upload_stores_nothing()
    {
        await using var images = await ImageShare.StartAsync(postgres, storage,
            services => services.Replace(ServiceDescriptor.Singleton(MemberActionLimits.Default)));
        var share = images.Share;
        var admin = await share.CompleteSetupAsync();
        var carla = await share.AddMemberAsync(admin, "contributor", "carla");
        var cleo = await share.AddMemberAsync(admin, "contributor", "cleo");
        var image = TestImages.Jpeg(640, 480);

        // Sixty uploads in ten minutes pass, whatever their outcome; refused bytes count like accepted ones.
        await carla.UploadAsync(image);
        for (var i = 1; i < MemberActionLimits.UploadsPerTenMinutes.Limit; i++)
        {
            using var response = await carla.SendImageAsync(HttpMethod.Post, "/api/web/images?purpose=video", [1, 2, 3, 4]);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.False(response.IsSuccessStatusCode);
        }
        var stored = (await images.StoredKeysAsync()).Count;

        // The next upload and a profile picture are refused before the body is read, and nothing reaches storage.
        foreach (var path in new[] { "/api/web/images?purpose=video", "/api/web/account/picture" })
        {
            using var response = await carla.SendImageAsync(path.Contains("picture", StringComparison.Ordinal) ? HttpMethod.Put : HttpMethod.Post, path, image);
            var error = await MemberClient.ReadError(response, HttpStatusCode.TooManyRequests);
            Assert.Equal(MemberActionThrottle.Code, error.Code);
            Assert.Contains("Too many uploads", error.Message, StringComparison.Ordinal);
            Assert.InRange(response.Headers.RetryAfter!.Delta!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10));
        }
        Assert.Equal(stored, (await images.StoredKeysAsync()).Count);

        // Uploads are their own kind: Carla can still save changes, and Cleo can upload.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(carla, HttpMethod.Put, DisplayName, new { displayName = "Carla" })).Status);
        await cleo.UploadAsync(image);

        share.Clock.Advance(MemberActionLimits.UploadsPerTenMinutes.Window);
        await carla.UploadAsync(image);
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task An_api_lookup_refused_by_the_daily_limit_is_never_reported_as_unknown_and_counts_nowhere()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var world = await M2World.CreateAsync(share);
        var video = (await world.Admin.PublishDirectlyAsync(M2Scenario.Create("v", "video", new { title = "Signal study" })))["v"];
        var known = HashScenario.Hash(701);
        await world.Cleo.AddVersionAsync(video, known);
        using (var limit = await world.Admin.PatchSettingsAsync(new() { ["api.daily_limit.reader"] = 2 }))
        {
            await MemberClient.Expect(limit, HttpStatusCode.OK);
        }
        using var api = share.NewApiClient((await world.Reader.CreateApiKeyAsync("Library")).Secret);
        Assert.Equal(HttpStatusCode.OK, (await SourceApi.LookupAsync(api, known)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SourceApi.LookupAsync(api, PacanidoFixture.NewUnknownOsHash())).Status);

        // Exhausted: single and batch lookups of a known hash answer 429 with a wait and without any result.
        var unknown = PacanidoFixture.NewUnknownOsHash();
        foreach (var (path, body) in new (string, object)[]
        {
            ("v1/lookup", new { hashes = new { oshash = known } }),
            ("v1/lookup/batch", new { items = new object[] { new { id = 1, hashes = new { oshash = known } }, new { id = 2, hashes = new { oshash = unknown } } } }),
        })
        {
            using var response = await api.PostAsJsonAsync(path, body);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.True(response.Headers.RetryAfter!.Delta > TimeSpan.Zero);
            Assert.Contains("\"code\":\"daily_limit_reached\"", text, StringComparison.Ordinal);
            foreach (var absent in new[] { "results", "not_found", "match", known, unknown, video })
            {
                Assert.DoesNotContain(absent, text, StringComparison.Ordinal);
            }
        }

        // Only the two answered lookups are in the statistics: one match, one miss.
        Assert.Equal("2|2|1|1", (await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT sum(requests) || '|' || sum(hash_checks) || '|' || sum(matches) || '|' || sum(misses) FROM api_usage_daily")).Single());
        Assert.Equal("2|2|1|1", (await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT sum(source_requests) || '|' || sum(hash_checks) || '|' || sum(matches) || '|' || sum(misses) FROM api_usage_totals_daily")).Single());

        // The web app keeps identifying for the same member.
        Assert.Equal("match", (await world.Reader.PostAsync<JsonObject>(Identify, new { oshash = known }))["outcome"]!.GetValue<string>());
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task Password_recovery_attempts_are_throttled_per_address_and_per_username()
    {
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = ClientAddressStartupFilter.Install });
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        await share.AddMemberAsync(admin, "reader", "rae");
        var codes = await rhea.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("rhea") });

        async Task<HttpStatusCode> RecoverAsync(string address, string username, string code)
        {
            using var client = share.NewMember();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/web/password-recovery/code")
            {
                Content = JsonContent.Create(new { username, code, newPassword = "a fresh and long passphrase" }),
            };
            request.Headers.Add(ClientAddressStartupFilter.Header, address);
            using var response = await client.Http.SendAsync(request);
            return response.StatusCode;
        }

        // Ten wrong codes from one address, then even the right code is refused from there.
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, await RecoverAsync("192.0.2.10", "rhea", $"WRONG-CODE-{i:00000}-AAAAA"));
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, await RecoverAsync("192.0.2.10", "rhea", codes.RecoveryCodes[0]));
        Assert.Equal(HttpStatusCode.TooManyRequests, await RecoverAsync("192.0.2.10", "rae", "WRONG-CODE-00000-BBBBB"));

        // New addresses do not reopen the username: its own limit counts the guesses from every address.
        Assert.Equal(HttpStatusCode.TooManyRequests, await RecoverAsync("198.51.100.7", "rhea", codes.RecoveryCodes[0]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await RecoverAsync("198.51.100.7", "rae", "WRONG-CODE-00000-BBBBB"));

        // The address limit ends after 15 minutes, the username limit after an hour; the code was never used up.
        share.Clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await RecoverAsync("192.0.2.10", "rae", "WRONG-CODE-00000-CCCCC"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await RecoverAsync("203.0.113.5", "rhea", codes.RecoveryCodes[0]));
        share.Clock.Advance(TimeSpan.FromMinutes(45));
        Assert.Equal(HttpStatusCode.OK, await RecoverAsync("203.0.113.5", "rhea", codes.RecoveryCodes[0]));

        // Recovery email requests are limited per address before anything else is checked, here a share without email.
        for (var i = 0; i < 5; i++)
        {
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await PostFromAsync(share, "192.0.2.20", "/api/web/password-recovery/email", new { username = $"someone{i}" }));
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostFromAsync(share, "192.0.2.20", "/api/web/password-recovery/email", new { username = "rhea" }));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await PostFromAsync(share, "192.0.2.21", "/api/web/password-recovery/email", new { username = "rhea" }));
    }

    private static async Task<HttpStatusCode> PostFromAsync(TestShare share, string address, string path, object body)
    {
        using var client = share.NewMember();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(ClientAddressStartupFilter.Header, address);
        using var response = await client.Http.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task A_backup_code_completes_exactly_one_of_two_racing_sign_ins()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var authenticator = await rhea.EnrollTwoFactorAsync(share);

        for (var round = 0; round < 3; round++)
        {
            var browsers = new[] { share.NewMember(), share.NewMember() };
            foreach (var browser in browsers)
            {
                await browser.StartSignInAsync("rhea");
            }
            var statuses = await Task.WhenAll(browsers.Select(async b =>
            {
                using var response = await b.SendAsync(HttpMethod.Post, "/api/web/session/second-factor", new { backupCode = authenticator.BackupCodes[round] });
                return response.StatusCode;
            }));
            Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.UnprocessableEntity));
        }
        Assert.Equal(authenticator.BackupCodes.Count - 3, await DatabaseSnapshot.ScalarAsync<long>(share.Database,
            "SELECT count(*) FROM account_codes WHERE kind = 'backup' AND used_at IS NULL"));
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task The_session_survives_a_browser_restart_and_ends_after_30_days_without_activity()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var rhea = await share.AddMemberAsync(admin, "reader", "rhea");
        var rheaId = await admin.MemberIdAsync("rhea");

        // The cookie is persistent: it carries an expiry 30 days ahead, so a browser keeps it across a restart.
        var cookie = rhea.Cookies.GetCookies(TestShare.BaseAddress).Single();
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30).UtcDateTime, cookie.Expires.ToUniversalTime(), TimeSpan.FromSeconds(1));

        // A visit after two days extends both the server session and the cookie.
        share.Clock.Advance(TimeSpan.FromDays(2));
        Assert.NotNull((await rhea.RefreshAsync()).Session);
        cookie = rhea.Cookies.GetCookies(TestShare.BaseAddress).Single();
        Assert.Equal(share.Clock.GetUtcNow().AddDays(30).UtcDateTime, cookie.Expires.ToUniversalTime(), TimeSpan.FromSeconds(1));

        // A restarted browser keeps only persistent cookies; with that one cookie the member is still signed in.
        share.Clock.Advance(TimeSpan.FromDays(29));
        var restarted = share.NewMember();
        restarted.Cookies.Add(TestShare.BaseAddress, new Cookie(cookie.Name, cookie.Value, "/") { Secure = true, HttpOnly = true, Expires = cookie.Expires });
        Assert.Equal("rhea", (await restarted.RefreshAsync()).Session!.Member.Username);
        Assert.Equal(HttpStatusCode.OK, await restarted.OrdinaryStatusAsync());

        // Thirty days without activity end it on the server, whatever the browser keeps.
        share.Clock.Advance(TimeSpan.FromDays(30));
        var stale = share.NewMember();
        stale.Cookies.Add(TestShare.BaseAddress, new Cookie(cookie.Name, cookie.Value, "/") { Secure = true, HttpOnly = true });
        Assert.Null((await stale.RefreshAsync()).Session);
        Assert.Equal(HttpStatusCode.Unauthorized, await stale.OrdinaryStatusAsync());
        Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM sessions WHERE member_id = '{rheaId}'"));
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task Disabling_an_account_ends_every_session_and_blocks_every_key_on_every_entry_point()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        foreach (var (username, disable) in new (string, Func<MemberClient, Guid, Task>)[]
        {
            ("sus", (member, id) => admin.SuspendAsync(id, new { })),
            ("del", (member, id) => member.PostAsync<JsonObject>("/api/web/account/deletion", new { currentPassword = TestShare.PasswordFor("del"), confirm = true })),
        })
        {
            var member = await share.AddMemberAsync(admin, "contributor", username);
            var second = share.NewMember();
            await second.SignInAsync(username);
            var read = (await member.CreateApiKeyAsync("Library")).Secret;
            var write = (await member.CreateApiKeyAsync("Editor", "read", "contribute", "manage_submissions")).Secret;
            var id = await admin.MemberIdAsync(username);
            using var contributions = new ContributionClient(share, write);
            Assert.Equal(HttpStatusCode.OK, await share.KeyStatusAsync(read));
            (await contributions.GetAsync("capabilities")).Expect(HttpStatusCode.OK);

            await disable(member, id);

            // Both browsers lose their sessions at once, on reads and on writes.
            foreach (var browser in new[] { member, second })
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await browser.OrdinaryStatusAsync());
                using var write1 = await browser.SendAsync(HttpMethod.Put, DisplayName, new { displayName = "Still here" });
                Assert.True(write1.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{username}: {write1.StatusCode}");
            }
            Assert.Equal(0L, await DatabaseSnapshot.ScalarAsync<long>(share.Database, $"SELECT count(*) FROM sessions WHERE member_id = '{id}'"));

            // Every key fails on the Metadata Source API and on the Contribution API, for reads and writes.
            foreach (var secret in new[] { read, write })
            {
                using var api = share.NewApiClient(secret);
                foreach (var call in new Func<Task<HttpResponseMessage>>[]
                {
                    () => api.GetAsync("v1/capabilities"),
                    () => api.PostAsJsonAsync("v1/lookup", new { hashes = new { oshash = PacanidoFixture.KnownOsHash } }),
                    () => api.GetAsync("contributions/v1/capabilities"),
                    () => api.PostAsJsonAsync("contributions/v1/drafts", ApiItems.Proposal(ApiItems.Create("t", "tag", new { name = "Harbor" }))),
                })
                {
                    using var response = await call();
                    Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                        $"{username}: {response.RequestMessage!.RequestUri} answered {(int)response.StatusCode}");
                }
            }
        }
    }

    [Fact]
    [Trait("Case", "M6-03")]
    public async Task One_time_credentials_are_stored_only_as_verifiers_and_never_reach_a_log()
    {
        var logs = new LogCapture();
        await using var share = await TestShare.StartAsync(postgres, new TestShareOptions { ConfigureServices = logs.Install });
        var admin = await share.CompleteSetupAsync();
        var invitation = await admin.InviteAsync("contributor");
        var rhea = await share.RegisterAsync(invitation.Token, "rhea");
        var key = (await rhea.CreateApiKeyAsync("Library", "read", "contribute")).Secret;
        // An Administrator issues a code only while the member has no personal codes, so the assisted code comes first.
        var rheaId = await admin.MemberIdAsync("rhea");
        var assisted = await admin.PostAsync<IssuedRecoveryCodeDto>($"/api/web/admin/members/{rheaId}/recovery-code", new { identityVerified = true });
        var recovery = await rhea.PostAsync<RecoveryCodesDto>("/api/web/account/recovery-codes", new { currentPassword = TestShare.PasswordFor("rhea") });
        var authenticator = await rhea.EnrollTwoFactorAsync(share);
        var pendingInvitation = await admin.InviteAsync("reader");
        var session = admin.Cookies.GetCookies(TestShare.BaseAddress).Single().Value;

        // Use some of them, so used codes and request logs are covered too.
        using (var api = share.NewApiClient(key))
        {
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("v1/capabilities")).StatusCode);
        }
        var second = share.NewMember();
        await second.StartSignInAsync("rhea");
        await second.CompleteSignInAsync(backupCode: authenticator.BackupCodes[0]);
        await share.NewMember().PostAsync<JsonObject>("/api/web/password-recovery/code",
            new { username = "rhea", code = recovery.RecoveryCodes[0], newPassword = "a fresh and long passphrase" });

        // The key's secret is base64url and may itself contain '_', so it is parsed, never split at the last '_':
        // a split can leave a piece of one or two characters, which some row of the dump contains by chance.
        Assert.True(ApiKeyToken.TryParse(key, out var keyToken));
        var secrets = new List<string>
        {
            TestShare.DefaultSetupCode, TestShare.PasswordFor(ShareScenario.AdministratorName), TestShare.PasswordFor("rhea"),
            "a fresh and long passphrase", invitation.Token, pendingInvitation.Token, key, keyToken.Secret, assisted.Code, session,
        };
        secrets.AddRange(recovery.RecoveryCodes);
        secrets.AddRange(authenticator.BackupCodes);
        secrets.AddRange([.. secrets.Where(s => s.Contains('-', StringComparison.Ordinal)).Select(s => s.Replace("-", "", StringComparison.Ordinal))]);

        // A value too short to be told from a chance match would make the search meaningless.
        Assert.All(secrets, secret => Assert.True(secret.Length >= 8, $"Credential {secrets.IndexOf(secret)} is too short to search for."));

        // Every row of every table, as text.
        var tables = await DatabaseSnapshot.TakeAsync(share.Database,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY 1");
        Assert.True(tables.Count > 30);
        var dump = new System.Text.StringBuilder();
        await using (var connection = new NpgsqlConnection(share.Database.ConnectionString))
        {
            await connection.OpenAsync();
            foreach (var table in tables)
            {
                await using var command = new NpgsqlCommand($"SELECT t::text FROM \"{table}\" t", connection);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    dump.AppendLine(reader.GetString(0));
                }
            }
        }
        var database = dump.ToString();
        var log = logs.Text;
        Assert.True(logs.Count > 0);
        foreach (var secret in secrets)
        {
            Assert.False(database.Contains(secret, StringComparison.OrdinalIgnoreCase), $"The database holds credential {secrets.IndexOf(secret)} in plain text.");
            Assert.False(log.Contains(secret, StringComparison.OrdinalIgnoreCase), $"The log holds credential {secrets.IndexOf(secret)}.");
        }
    }
}
