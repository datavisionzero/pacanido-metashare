using System.Collections.Concurrent;
using Metashare.Server.Features.Email;
using Metashare.Server.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metashare.TestHost;

/// <summary>A delivered test message as the browser suite reads it.</summary>
public sealed record CapturedMail(DateTimeOffset At, string To, string Subject, string Body);

/// <summary>
/// Captures email instead of delivering it, so browser tests can read verification and invitation links. A host
/// named <c>fail.invalid</c> simulates a failing SMTP server.
/// </summary>
public sealed class CapturingEmailTransport(TimeProvider clock) : IEmailTransport
{
    public const string FailingHost = "fail.invalid";

    private readonly ConcurrentQueue<CapturedMail> _messages = new();

    public IReadOnlyList<CapturedMail> Messages => [.. _messages];

    public Task SendAsync(SmtpServer server, EmailMessage message, CancellationToken cancellationToken)
    {
        if (string.Equals(server.Host, FailingHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new EmailDeliveryException("The SMTP server could not be reached. Check the host name and the port.");
        }
        _messages.Enqueue(new CapturedMail(clock.GetUtcNow(), message.To, message.Subject, message.Body));
        return Task.CompletedTask;
    }

    public void Clear() => _messages.Clear();
}

/// <summary>Test-only endpoints under <c>/test-host/mail</c> to read and clear captured email.</summary>
public sealed class MailCaptureModule : IFeatureModule
{
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<CapturingEmailTransport>();
        services.Replace(ServiceDescriptor.Singleton<IEmailTransport>(sp => sp.GetRequiredService<CapturingEmailTransport>()));
    }

    public void MapEndpoints(MetashareRoutes routes)
    {
        var mail = routes.Root.MapGroup("/test-host/mail");
        mail.MapGet("", (string? to, CapturingEmailTransport transport) => new
        {
            items = transport.Messages.Where(m => to is null || string.Equals(m.To, to, StringComparison.OrdinalIgnoreCase)),
        });
        mail.MapDelete("", (CapturingEmailTransport transport) =>
        {
            transport.Clear();
            return Results.NoContent();
        });
    }
}
