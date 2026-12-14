using System.Security.Cryptography;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Features.Settings;
using Microsoft.AspNetCore.DataProtection;

namespace Metashare.Server.Features.Email;

/// <summary>
/// Sends email with the share's SMTP settings. The SMTP password is stored encrypted with the Data Protection key ring
/// and decrypted only for a delivery. Message bodies may contain links with tokens, so neither bodies nor recipients
/// are ever logged.
/// </summary>
public sealed class EmailDelivery(ShareSettingsStore settings, IDataProtectionProvider dataProtection, IEmailTransport transport, ILogger<EmailDelivery> logger)
{
    private IDataProtector Protector => dataProtection.CreateProtector("Metashare.SmtpPassword.v1");

    public string Protect(string password) => Protector.Protect(password);

    /// <summary>Decrypts a stored password, or returns null when the key ring cannot read it.</summary>
    public string? Unprotect(string protectedPassword)
    {
        try
        {
            return Protector.Unprotect(protectedPassword);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>The SMTP server described by a settings snapshot, or null while delivery is off or incomplete.</summary>
    public SmtpServer? ServerFrom(ShareSettingsSnapshot snapshot)
    {
        if (!ShareSettings.EmailDeliveryConfigured(snapshot))
        {
            return null;
        }
        string? password = null;
        if (snapshot.Get(ShareSettings.SmtpPassword) is { } protectedPassword)
        {
            password = Unprotect(protectedPassword);
            if (password is null)
            {
                logger.LogWarning("The stored SMTP password cannot be decrypted; enter it again in the email settings");
            }
        }
        return new SmtpServer(
            snapshot.Get(ShareSettings.SmtpHost)!,
            snapshot.Get(ShareSettings.SmtpPort),
            snapshot.Get(ShareSettings.SmtpSecurity),
            snapshot.Get(ShareSettings.SmtpUsername),
            password,
            snapshot.Get(ShareSettings.SmtpSender)!);
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        ShareSettings.EmailDeliveryConfigured(await settings.GetAsync(cancellationToken));

    /// <summary>Sends through the given server. Throws <see cref="EmailDeliveryException"/> when delivery fails.</summary>
    public async Task SendAsync(SmtpServer server, EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await transport.SendAsync(server, message, cancellationToken);
        }
        catch (EmailDeliveryException ex)
        {
            logger.LogWarning("Email delivery through the configured SMTP server failed: {Reason}", ex.Message);
            throw;
        }
    }

    /// <summary>Sends with the stored settings. Returns false when delivery is off or fails; the caller decides what to report.</summary>
    public async Task<bool> TrySendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var server = ServerFrom(await settings.GetAsync(cancellationToken));
        if (server is null)
        {
            return false;
        }
        try
        {
            await SendAsync(server, message, cancellationToken);
            return true;
        }
        catch (EmailDeliveryException)
        {
            return false;
        }
    }

    public static MetashareException Unavailable() =>
        new(ErrorKind.Conflict, "email_unavailable", "Email delivery is not configured on this share.");
}
