using System.Text;
using Metashare.Core.Errors;

namespace Metashare.Core.Accounts;

/// <summary>
/// Password rules: 10 to 256 characters, any characters including spaces so passphrases and password managers work,
/// not the username, and not on the embedded list of common passwords. No external service is contacted.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;
    public const int MaxLength = 256;

    private static readonly Lazy<HashSet<string>> Blocklist = new(LoadBlocklist);

    public static void Validate(string? password, string? username, string field, FieldErrors errors)
    {
        if (string.IsNullOrEmpty(password))
        {
            errors.Add(field, "required", "Enter a password.");
            return;
        }
        var length = AccountRules.CountCharacters(password);
        if (length < MinLength)
        {
            errors.Add(field, "too_short", $"Use at least {MinLength} characters for the password.");
            return;
        }
        if (length > MaxLength)
        {
            errors.Add(field, "too_long", $"Use at most {MaxLength} characters for the password.");
            return;
        }
        var normalized = password.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        if (username is not null && normalized == AccountRules.NormalizeUsername(username))
        {
            errors.Add(field, "matches_username", "Choose a password that differs from the username.");
            return;
        }
        if (IsCommon(password))
        {
            errors.Add(field, "common_password", "This password is too common. Choose a less predictable one.");
        }
    }

    public static bool IsCommon(string password)
    {
        var normalized = password.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();
        if (Blocklist.Value.Contains(normalized))
        {
            return true;
        }
        // A single repeated character is as weak as any listed password.
        return normalized.Length > 0 && normalized.All(c => c == normalized[0]);
    }

    internal static int BlocklistCount => Blocklist.Value.Count;

    private static HashSet<string> LoadBlocklist()
    {
        const string name = "Metashare.Core.Accounts.common-passwords.txt";
        using var stream = typeof(PasswordPolicy).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource {name} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var set = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
            {
                set.Add(line);
            }
        }
        return set;
    }
}
