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

    /// <summary>Optional settings such as <c>registration</c>, <c>emailPolicy</c>, and <c>artworkEnabled</c>.</summary>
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
public sealed record SetupEnvironment(bool SmtpConfigured, bool ObjectStorageConfigured);

/// <summary>A validated setup with normalized values and the complete set of initial settings.</summary>
public sealed record ValidatedSetup(
    string ShareName,
    string Username,
    string Password,
    string? Email,
    string? DisplayName,
    ShareSettingsChanges Settings);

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
        ApplySettings(request.Settings, environment, settings, email, errors);

        errors.ThrowIfAny();

        settings.Set(ShareSettings.ShareName, shareName);
        settings.FillDefaults();
        return new ValidatedSetup(shareName!, username!, admin.Password!, email, displayName, settings);
    }

    private static void ApplySettings(JsonObject? input, SetupEnvironment environment, ShareSettingsChanges settings, string? adminEmail, FieldErrors errors)
    {
        if (input is null)
        {
            return;
        }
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
                    else if (registration != RegistrationMode.Invitation)
                    {
                        errors.Add(field, "not_supported", "This build supports invitation-only registration.");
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
                    else if (policy == EmailPolicy.Required && !environment.SmtpConfigured)
                    {
                        errors.Add(field, "smtp_required", "Configure working email delivery before requiring verified email addresses.");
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
                default:
                    errors.Add(field, "unknown_setting", $"The setting '{name}' is not supported.");
                    break;
            }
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
