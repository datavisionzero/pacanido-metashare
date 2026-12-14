using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// A real SMTP server (Mailpit) for tests that prove working delivery. Take it as a class fixture. It listens on fixed
/// local ports so the server under test reaches it at 127.0.0.1; set <c>METASHARE_TEST_MAILPIT_SMTP_PORT</c> and
/// <c>METASHARE_TEST_MAILPIT_HTTP_PORT</c> to move them.
/// </summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    public const string Image = "axllent/mailpit:v1.27.11";

    private readonly IContainer _container;
    private readonly HttpClient _http;

    public MailpitFixture()
    {
        SmtpPort = Port("METASHARE_TEST_MAILPIT_SMTP_PORT", 5210);
        HttpPort = Port("METASHARE_TEST_MAILPIT_HTTP_PORT", 5211);
        _container = new ContainerBuilder(Image)
            .WithPortBinding(SmtpPort, 1025)
            .WithPortBinding(HttpPort, 8025)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/api/v1/info")))
            .Build();
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{HttpPort}/") };
    }

    public int SmtpPort { get; }

    public int HttpPort { get; }

    public string Host => "127.0.0.1";

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _container.DisposeAsync();
    }

    /// <summary>Waits for a message to the address and returns its subject and plain-text body.</summary>
    public async Task<(string Subject, string Text)> WaitForMessageAsync(string to, string? subjectContains = null)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var search = await _http.GetFromJsonAsync<JsonObject>($"api/v1/search?query={Uri.EscapeDataString($"to:\"{to}\"")}");
            var match = search?["messages"]?.AsArray()
                .FirstOrDefault(m => subjectContains is null || m!["Subject"]!.GetValue<string>().Contains(subjectContains, StringComparison.Ordinal));
            if (match is not null)
            {
                var message = await _http.GetFromJsonAsync<JsonObject>($"api/v1/message/{match["ID"]!.GetValue<string>()}");
                return (message!["Subject"]!.GetValue<string>(), message["Text"]!.GetValue<string>());
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("No message arrived for the address.");
    }

    private static int Port(string variable, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(variable), out var port) ? port : fallback;
}
