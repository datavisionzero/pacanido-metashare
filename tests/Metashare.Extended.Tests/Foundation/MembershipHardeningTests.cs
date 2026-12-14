using System.Net;
using System.Net.Http.Json;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Foundation;

/// <summary>
/// Guessing limits that hold under parallel requests and many client addresses, and the request size limit of the web
/// API.
/// </summary>
public sealed class MembershipHardeningTests(PostgresFixture postgres)
{
    private static TestShareOptions WithAddresses(TestShareOptions? options = null) =>
        (options ?? new TestShareOptions()) with { ConfigureServices = ClientAddressStartupFilter.Install };

    private static async Task<HttpStatusCode> PostFromAsync(TestShare share, string address, string path, object body)
    {
        using var client = share.NewMember();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(ClientAddressStartupFilter.Header, address);
        using var response = await client.Http.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task Parallel_wrong_passwords_cannot_pass_the_per_account_limit()
    {
        await using var share = await TestShare.StartAsync(postgres, WithAddresses());
        await share.CompleteSetupAsync();

        var statuses = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ =>
            PostFromAsync(share, "198.51.100.7", "/api/web/session", new { username = ShareScenario.AdministratorName, password = "a wrong guess" })));
        Assert.Equal(5, statuses.Count(s => s == HttpStatusCode.Unauthorized));
        Assert.Equal(35, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Guesses_against_one_username_are_limited_across_many_addresses()
    {
        await using var share = await TestShare.StartAsync(postgres, WithAddresses());
        var admin = await share.CompleteSetupAsync();
        await share.AddMemberAsync(admin, "reader", "rhea");

        // Five guesses each from ten addresses use up the per-username limit of fifty.
        for (var host = 1; host <= 10; host++)
        {
            for (var guess = 0; guess < 5; guess++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, await PostFromAsync(share, $"192.0.2.{host}", "/api/web/session",
                    new { username = "rhea", password = $"wrong guess {guess}" }));
            }
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostFromAsync(share, "192.0.2.200", "/api/web/session",
            new { username = "rhea", password = TestShare.PasswordFor("rhea") }));

        // Other accounts are unaffected.
        Assert.Equal(HttpStatusCode.OK, await PostFromAsync(share, "192.0.2.200", "/api/web/session",
            new { username = ShareScenario.AdministratorName, password = TestShare.PasswordFor(ShareScenario.AdministratorName) }));
    }

    [Fact]
    [Trait("Case", "M1-07")]
    public async Task Parallel_invalid_setup_codes_are_throttled_and_the_installation_stays_unconfigured()
    {
        await using var share = await TestShare.StartAsync(postgres, WithAddresses());
        var request = new
        {
            setupCode = "WRONG-SETUP-CODE-0000",
            shareName = "Guessed Archive",
            administrator = new { username = "intruder", password = TestShare.PasswordFor("intruder") },
        };

        var statuses = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => PostFromAsync(share, "198.51.100.20", "/api/web/setup", request)));
        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.Forbidden));
        Assert.Equal(20, statuses.Count(s => s == HttpStatusCode.TooManyRequests));

        // Even the right code waits once the limit is reached; another address can still finish setup.
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostFromAsync(share, "198.51.100.20", "/api/web/setup", request with { setupCode = TestShare.DefaultSetupCode }));
        Assert.Equal("pending", (await share.NewMember().BootstrapAsync()).Setup);
        Assert.Equal(HttpStatusCode.Created, await PostFromAsync(share, "198.51.100.21", "/api/web/setup", request with { setupCode = TestShare.DefaultSetupCode }));
    }

    [Fact]
    public async Task One_invitation_cannot_probe_usernames_beyond_its_limit_even_from_new_addresses()
    {
        await using var share = await TestShare.StartAsync(postgres, WithAddresses());
        var admin = await share.CompleteSetupAsync();
        var invitation = await admin.InviteAsync("reader");

        for (var attempt = 0; attempt < 10; attempt++)
        {
            Assert.Equal(HttpStatusCode.Conflict, await PostFromAsync(share, $"203.0.113.{attempt + 1}", "/api/web/registration",
                new { invitationToken = invitation.Token, username = ShareScenario.AdministratorName, password = TestShare.PasswordFor("someone") }));
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostFromAsync(share, "203.0.113.99", "/api/web/registration",
            new { invitationToken = invitation.Token, username = "fresh-name", password = TestShare.PasswordFor("fresh-name") }));

        // Another invitation is unaffected.
        var other = await admin.InviteAsync("reader");
        Assert.Equal(HttpStatusCode.Created, await PostFromAsync(share, "203.0.113.99", "/api/web/registration",
            new { invitationToken = other.Token, username = "fresh-name", password = TestShare.PasswordFor("fresh-name") }));
    }

    [Fact]
    public async Task Oversized_web_requests_are_refused_with_a_clear_error()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var padding = new string('x', 2 * 1024 * 1024);

        // With a declared length.
        using (var declared = await admin.SendAsync(HttpMethod.Put, "/api/web/admin/documents/community_rules/draft", new { body = padding, version = 0 }))
        {
            var error = await MemberClient.ReadError(declared, HttpStatusCode.RequestEntityTooLarge);
            Assert.Equal("request_too_large", error.Code);
        }

        // Without one: the body is streamed in chunks and cut off at the limit.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/web/session"))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes($"{{\"username\":\"{padding}\",\"password\":\"x\"}}");
            request.Content = new StreamContent(new UnknownLengthStream(bytes));
            request.Content.Headers.ContentType = new("application/json");
            using var chunked = await share.NewMember().Http.SendAsync(request);
            var error = await MemberClient.ReadError(chunked, HttpStatusCode.RequestEntityTooLarge);
            Assert.Equal("request_too_large", error.Code);
        }

        // A request below the limit still works.
        using var small = await admin.SendAsync(HttpMethod.Put, "/api/web/admin/documents/community_rules/draft", new { body = new string('x', 90_000), version = 0 });
        await MemberClient.Expect(small, HttpStatusCode.OK);
    }

    /// <summary>A readable stream that does not report its length, so the client sends it chunked.</summary>
    private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }
}
