using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Metashare.Server.Features.Email;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Captures email in memory instead of delivering it. A host named <see cref="FailingHost"/> behaves like an unreachable
/// SMTP server. Use <see cref="Install"/> in <see cref="TestShareOptions.ConfigureServices"/>.
/// </summary>
public sealed partial class RecordingEmailTransport : IEmailTransport
{
    public const string FailingHost = "fail.invalid";

    private readonly ConcurrentQueue<(SmtpServer Server, EmailMessage Message)> _sent = new();

    public IReadOnlyList<EmailMessage> Messages => [.. _sent.Select(s => s.Message)];

    public IReadOnlyList<SmtpServer> Servers => [.. _sent.Select(s => s.Server)];

    public Task SendAsync(SmtpServer server, EmailMessage message, CancellationToken cancellationToken)
    {
        if (string.Equals(server.Host, FailingHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new EmailDeliveryException("The SMTP server could not be reached. Check the host name and the port.");
        }
        _sent.Enqueue((server, message));
        return Task.CompletedTask;
    }

    public void Install(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton<IEmailTransport>(this));

    /// <summary>The token in the fragment of the last link sent to the address, for example a verification link.</summary>
    public string LastToken(string to, string path)
    {
        var message = Messages.Last(m => string.Equals(m.To, to, StringComparison.OrdinalIgnoreCase));
        var match = Regex.Match(message.Body, $"https://share\\.test/{Regex.Escape(path)}#(?<token>[A-Za-z0-9_-]+)");
        Assert.True(match.Success, "The message contains no link of the expected kind.");
        return match.Groups["token"].Value;
    }
}
