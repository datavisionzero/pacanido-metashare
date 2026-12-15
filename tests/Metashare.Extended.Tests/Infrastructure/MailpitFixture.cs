using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// A real SMTP server (Mailpit) for tests that prove working delivery. Take it as a class fixture. Each instance binds
/// free local ports that Docker assigns, so several test classes and several runs on one machine never collide. The
/// server under test reaches it at 127.0.0.1 and <see cref="SmtpPort"/> once the fixture has started.
/// </summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    public const string Image = "axllent/mailpit:v1.27.11";

    private readonly IContainer _container = new ContainerBuilder(Image)
        .WithPortBinding(1025, assignRandomHostPort: true)
        .WithPortBinding(8025, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/api/v1/info")))
        .Build();

    private HttpClient? _client;

    public int SmtpPort { get; private set; }

    public int HttpPort { get; private set; }

    public string Host => "127.0.0.1";

    private HttpClient Http => _client ?? throw new InvalidOperationException("The Mailpit fixture has not started.");

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        SmtpPort = _container.GetMappedPublicPort(1025);
        HttpPort = _container.GetMappedPublicPort(8025);
        _client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{HttpPort}/") };
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _container.DisposeAsync();
    }

    /// <summary>Waits for a message to the address and returns its subject and plain-text body.</summary>
    public async Task<(string Subject, string Text)> WaitForMessageAsync(string to, string? subjectContains = null)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var search = await Http.GetFromJsonAsync<JsonObject>($"api/v1/search?query={Uri.EscapeDataString($"to:\"{to}\"")}");
            var match = search?["messages"]?.AsArray()
                .FirstOrDefault(m => subjectContains is null || m!["Subject"]!.GetValue<string>().Contains(subjectContains, StringComparison.Ordinal));
            if (match is not null)
            {
                var message = await Http.GetFromJsonAsync<JsonObject>($"api/v1/message/{match["ID"]!.GetValue<string>()}");
                return (message!["Subject"]!.GetValue<string>(), message["Text"]!.GetValue<string>());
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("No message arrived for the address.");
    }

    /// <summary>The number of messages Mailpit holds for the address.</summary>
    public async Task<int> CountMessagesAsync(string to)
    {
        var search = await Http.GetFromJsonAsync<JsonObject>($"api/v1/search?query={Uri.EscapeDataString($"to:\"{to}\"")}");
        return search?["messages"]?.AsArray().Count ?? 0;
    }

}
