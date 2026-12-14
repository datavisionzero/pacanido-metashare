using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Metashare.Core.Settings;
using MimeKit;

namespace Metashare.Server.Features.Email;

/// <summary>The SMTP server to deliver through, with the password already decrypted. Never log it.</summary>
public sealed record SmtpServer(string Host, int Port, SmtpSecurity Security, string? Username, string? Password, string Sender)
{
    public override string ToString() => $"{Host}:{Port}";
}

/// <summary>A plain-text message to one recipient.</summary>
public sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Why a delivery failed, in words safe to show an Administrator. Never contains credentials.</summary>
public sealed class EmailDeliveryException(string reason, Exception? inner = null) : Exception(reason, inner)
{
    public EmailDeliveryException()
        : this("The message could not be delivered.")
    {
    }

    public EmailDeliveryException(string reason)
        : this(reason, null)
    {
    }
}

/// <summary>
/// Delivers one message through an SMTP server. The production implementation uses MailKit; the fixture host and the
/// extended tests replace it to capture messages.
/// </summary>
public interface IEmailTransport
{
    /// <exception cref="EmailDeliveryException">The server could not be reached or refused the message.</exception>
    Task SendAsync(SmtpServer server, EmailMessage message, CancellationToken cancellationToken);
}

public sealed class SmtpEmailTransport : IEmailTransport
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task SendAsync(SmtpServer server, EmailMessage message, CancellationToken cancellationToken)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(server.Sender));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new TextPart("plain") { Text = message.Body };

        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
        try
        {
            var options = server.Security switch
            {
                SmtpSecurity.None => SecureSocketOptions.None,
                SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
                SmtpSecurity.Tls => SecureSocketOptions.SslOnConnect,
                _ => SecureSocketOptions.StartTls,
            };
            await client.ConnectAsync(server.Host, server.Port, options, cancellationToken);
            if (server.Username is { } username)
            {
                await client.AuthenticateAsync(username, server.Password ?? "", cancellationToken);
            }
            await client.SendAsync(mime, cancellationToken);
            await client.DisconnectAsync(quit: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new EmailDeliveryException(Describe(ex), ex);
        }
    }

    private static string Describe(Exception ex) => ex switch
    {
        MailKit.Security.AuthenticationException => "The SMTP server rejected the user name or password.",
        SslHandshakeException or System.Security.Authentication.AuthenticationException =>
            "The secure connection to the SMTP server failed. Check the security mode and the port.",
        SmtpCommandException command => $"The SMTP server refused the message (status {(int)command.StatusCode}).",
        SmtpProtocolException => "The SMTP server responded unexpectedly. Check the security mode and the port.",
        SocketException or IOException or TimeoutException or OperationCanceledException =>
            "The SMTP server could not be reached. Check the host name and the port.",
        ServiceNotConnectedException or ServiceNotAuthenticatedException => "The SMTP connection ended unexpectedly.",
        FormatException or ParseException => "An email address is not valid.",
        _ => "The message could not be delivered.",
    };
}
