using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Settings;

namespace Metashare.Core.Setup;

/// <summary>The setup request shared by the web wizard and <c>setup init</c>. Field names match the web API.</summary>
public sealed record SetupRequest
{
    public string? SetupCode { get; init; }

    public string? ShareName { get; init; }

    public SetupAdministrator? Administrator { get; init; }

    /// <summary>
    /// Optional settings: <c>registration</c>, <c>defaultRole</c>, <c>emailPolicy</c>, <c>invitationValidityDays</c>,
    /// <c>smtp</c> (<c>host</c>, <c>port</c>, <c>security</c>, <c>username</c>, <c>password</c>, <c>senderAddress</c>),
    /// <c>minimumConfirmations</c>, <c>auditRetentionDays</c>, and <c>artworkEnabled</c>.
    /// </summary>
    public JsonObject? Settings { get; init; }
}

public sealed record SetupAdministrator
{
    public string? Username { get; init; }

    public string? Password { get; init; }

    public string? Email { get; init; }

    public string? DisplayName { get; init; }
}

/// <summary>What the installation can offer, which limits the settings setup may choose.</summary>
/// <param name="ObjectStorageConfigured">Whether object storage is configured and its connection is verified.</param>
public sealed record SetupEnvironment(bool ObjectStorageConfigured);

/// <summary>
/// A validated setup with normalized values and the complete set of initial settings. The SMTP password is kept apart,
/// because the server stores it only encrypted.
/// </summary>
public sealed record ValidatedSetup(
    string ShareName,
    string Username,
    string Password,
    string? Email,
    string? DisplayName,
    ShareSettingsChanges Settings,
    string? SmtpPassword = null)
{
    /// <summary>Whether setup chose verified email addresses, which needs a test delivery before completion.</summary>
    public bool RequiresDeliveryTest =>
        Settings.Values.TryGetValue(ShareSettings.EmailPolicy.Key, out var policy)
        && ShareSettings.EmailPolicy.FromJson(policy) == EmailPolicy.Required;
}

/// <summary>Validates setup input and applies the defaults. Both setup paths call this, so their rules cannot drift.</summary>
public static class SetupValidator
{
    public static ValidatedSetup Validate(SetupRequest request, SetupEnvironment environment)
    {
        var errors = new FieldErrors();

        var shareName = request.ShareName?.Trim();
        if (string.IsNullOrEmpty(shareName))
        {
            errors.Add("shareName", "required", "Enter a name for the share.");
        }
        else if (ShareSettings.ShareName.Validate(shareName) is { } nameError)
        {
            errors.Add("shareName", "length", nameError);
        }

        var admin = request.Administrator ?? new SetupAdministrator();
        var username = AccountRules.ValidateUsername(admin.Username, "administrator.username", errors);
        PasswordPolicy.Validate(admin.Password, username ?? admin.Username, "administrator.password", errors);
        var email = AccountRules.ValidateEmail(admin.Email, "administrator.email", errors);
        var displayName = AccountRules.ValidateDisplayName(admin.DisplayName, "administrator.displayName", errors);

        var settings = new ShareSettingsChanges();
        var smtpPassword = ApplySettings(request.Settings, environment, settings, email, errors);

        errors.ThrowIfAny();

        settings.Set(ShareSettings.ShareName, shareName);
        if (environment.ObjectStorageConfigured)
        {
            // With a verified storage connection, setup enables artwork unless the request turns it off, and profile
            // pictures are available (vision: object storage connection).
            if (!settings.Values.ContainsKey(ShareSettings.ArtworkEnabled.Key))
            {
                settings.Set(ShareSettings.ArtworkEnabled, true);
            }
            settings.Set(ShareSettings.ProfilePicturesEnabled, true);
        }
        settings.FillDefaults();
        return new ValidatedSetup(shareName!, username!, admin.Password!, email, displayName, settings, smtpPassword);
    }

    private static string? ApplySettings(JsonObject? input, SetupEnvironment environment, ShareSettingsChanges settings, string? adminEmail, FieldErrors errors)
    {
        if (input is null)
        {
            return null;
        }
        string? smtpPassword = null;
        var smtpSupplied = input.ContainsKey("smtp") && input["smtp"] is JsonObject;
        foreach (var (name, value) in input)
        {
            var field = $"settings.{name}";
            switch (name)
            {
                case "registration":
                    if (ReadString(value) is not { } mode || !TryParseEnum<RegistrationMode>(mode, out var registration))
                    {
                        errors.Add(field, "invalid_value", "Choose invitation or open registration.");
                    }
                    else
                    {
                        settings.Set(ShareSettings.Registration, registration);
                    }
                    break;
                case "emailPolicy":
                    if (ReadString(value) is not { } policyText || !TryParseEnum<EmailPolicy>(policyText, out var policy))
                    {
                        errors.Add(field, "invalid_value", "Choose disabled, optional, or required.");
                    }
                    else if (policy == EmailPolicy.Required && !smtpSupplied)
                    {
                        errors.Add(field, "smtp_required", "Configure working email delivery before requiring verified email addresses.");
                    }
                    else if (policy == EmailPolicy.Required && adminEmail is null)
                    {
                        errors.Add("administrator.email", "required", "Enter the Administrator's email address. Setup sends a test message to it.");
                    }
                    else if (policy == EmailPolicy.Disabled && adminEmail is not null)
                    {
                        errors.Add("administrator.email", "email_disabled", "Leave the email address empty while email is disabled.");
                    }
                    else
                    {
                        settings.Set(ShareSettings.EmailPolicy, policy);
                    }
                    break;
                case "artworkEnabled":
                    if (value is not JsonValue v || !v.TryGetValue<bool>(out var artwork))
                    {
                        errors.Add(field, "invalid_value", "Use true or false.");
                    }
                    else if (artwork && !environment.ObjectStorageConfigured)
                    {
                        errors.Add(field, "object_storage_required", "Configure object storage before enabling artwork.");
                    }
                    else
                    {
                        settings.Set(ShareSettings.ArtworkEnabled, artwork);
                    }
                    break;
                case "defaultRole":
                    if (ReadString(value) is not { } roleText || !Members.Roles.TryParse(roleText, out var role)
                        || ShareSettings.DefaultRole.Validate(role) is not null)
                    {
                        errors.Add(field, "invalid_value", "Choose reader or contributor as the default role.");
                    }
                    else
                    {
                        settings.Set(ShareSettings.DefaultRole, role);
                    }
                    break;
                case "invitationValidityDays":
                    SetInteger(value, field, ShareSettings.InvitationValidityDays, settings, errors);
                    break;
                case "minimumConfirmations":
                    SetInteger(value, field, ShareSettings.MinimumConfirmations, settings, errors);
                    break;
                case "auditRetentionDays":
                    SetInteger(value, field, ShareSettings.AuditRetentionDays, settings, errors);
                    break;
                case "smtp":
                    if (value is not JsonObject smtp)
                    {
                        errors.Add(field, "invalid_value", "Describe the SMTP server as an object.");
                    }
                    else
                    {
                        smtpPassword = ApplySmtp(smtp, field, settings, errors);
                    }
                    break;
                default:
                    errors.Add(field, "unknown_setting", $"The setting '{name}' is not supported.");
                    break;
            }
        }
        return smtpPassword;
    }

    private static string? ApplySmtp(JsonObject smtp, string prefix, ShareSettingsChanges settings, FieldErrors errors)
    {
        string? password = null;
        foreach (var (name, value) in smtp)
        {
            var field = $"{prefix}.{name}";
            switch (name)
            {
                case "host":
                    SetText(ReadString(value)?.Trim(), field, ShareSettings.SmtpHost, settings, errors);
                    break;
                case "port":
                    SetInteger(value, field, ShareSettings.SmtpPort, settings, errors);
                    break;
                case "security":
                    if (ReadString(value) is not { } securityText || !TryParseEnum<SmtpSecurity>(securityText, out var security))
                    {
                        errors.Add(field, "invalid_value", "Choose none, start_tls, or tls.");
                    }
                    else
                    {
                        settings.Set(ShareSettings.SmtpSecurity, security);
                    }
                    break;
                case "username":
                    SetText(ReadString(value), field, ShareSettings.SmtpUsername, settings, errors);
                    break;
                case "password":
                    password = ReadString(value) is { Length: > 0 } p ? p : null;
                    break;
                case "senderAddress":
                    SetText(ReadString(value)?.Trim(), field, ShareSettings.SmtpSender, settings, errors);
                    break;
                default:
                    errors.Add(field, "unknown_setting", $"The SMTP setting '{name}' is not supported.");
                    break;
            }
        }
        if (!settings.Values.ContainsKey(ShareSettings.SmtpHost.Key) && !errors.Items.Any(e => e.Field == $"{prefix}.host"))
        {
            errors.Add($"{prefix}.host", "required", "Enter the SMTP server.");
        }
        if (!settings.Values.ContainsKey(ShareSettings.SmtpSender.Key) && !errors.Items.Any(e => e.Field == $"{prefix}.senderAddress"))
        {
            errors.Add($"{prefix}.senderAddress", "required", "Enter a sender address.");
        }
        settings.Set(ShareSettings.SmtpEnabled, true);
        return password;
    }

    private static void SetText(string? text, string field, ShareSetting<string?> setting, ShareSettingsChanges settings, FieldErrors errors)
    {
        var value = string.IsNullOrEmpty(text) ? null : text;
        if (setting.Validate(value) is { } error)
        {
            errors.Add(field, "invalid_value", error);
        }
        else if (value is not null)
        {
            settings.Set(setting, value);
        }
    }

    private static void SetInteger(JsonNode? node, string field, ShareSetting<int> setting, ShareSettingsChanges settings, FieldErrors errors)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || !v.TryGetValue<int>(out var number))
        {
            errors.Add(field, "invalid_value", "Enter a whole number.");
        }
        else if (setting.Validate(number) is { } error)
        {
            errors.Add(field, "out_of_range", error);
        }
        else
        {
            settings.Set(setting, number);
        }
    }

    private static string? ReadString(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static bool TryParseEnum<T>(string text, out T value)
        where T : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (string.Equals(JsonNamingPolicy.SnakeCaseLower.ConvertName(candidate.ToString()), text, StringComparison.Ordinal))
            {
                value = candidate;
                return true;
            }
        }
        value = default;
        return false;
    }
}
