using System.Globalization;
using System.Text;
using Metashare.Core.Errors;

namespace Metashare.Core.Accounts;

/// <summary>Validation rules for usernames, display names, and email addresses.</summary>
public static class AccountRules
{
    public const int UsernameMinLength = 3;
    public const int UsernameMaxLength = 32;
    public const int DisplayNameMaxLength = 64;
    public const int EmailMaxLength = 254;

    /// <summary>
    /// Validates a username. Usernames use ASCII letters, digits, dots, hyphens, and underscores, start with a letter
    /// or digit, and are unique without regard to case. Returns the trimmed username.
    /// </summary>
    public static string? ValidateUsername(string? value, string field, FieldErrors errors)
    {
        var username = value?.Trim() ?? "";
        if (username.Length == 0)
        {
            errors.Add(field, "required", "Enter a username.");
            return null;
        }
        if (username.Length is < UsernameMinLength or > UsernameMaxLength)
        {
            errors.Add(field, "length", $"Use {UsernameMinLength} to {UsernameMaxLength} characters for the username.");
            return null;
        }
        if (!char.IsAsciiLetterOrDigit(username[0]) || !username.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
        {
            errors.Add(field, "invalid_characters",
                "Use letters, digits, dots, hyphens, and underscores, and start with a letter or digit.");
            return null;
        }
        return username;
    }

    /// <summary>The key used for case-insensitive uniqueness and sign-in.</summary>
    public static string NormalizeUsername(string username) => username.Trim().ToLowerInvariant();

    /// <summary>Validates an optional display name. Returns null when blank.</summary>
    public static string? ValidateDisplayName(string? value, string field, FieldErrors errors)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        name = name.Normalize(NormalizationForm.FormC);
        if (CountCharacters(name) > DisplayNameMaxLength)
        {
            errors.Add(field, "length", $"Use at most {DisplayNameMaxLength} characters for the display name.");
            return null;
        }
        if (name.Any(char.IsControl))
        {
            errors.Add(field, "invalid_characters", "Remove control characters from the display name.");
            return null;
        }
        return name;
    }

    /// <summary>Validates an optional email address. Returns null when blank.</summary>
    public static string? ValidateEmail(string? value, string field, FieldErrors errors)
    {
        var email = value?.Trim();
        if (string.IsNullOrEmpty(email))
        {
            return null;
        }
        var at = email.IndexOf('@', StringComparison.Ordinal);
        var valid = email.Length <= EmailMaxLength
            && at > 0
            && at == email.LastIndexOf('@')
            && at < email.Length - 1
            && email[(at + 1)..].Contains('.', StringComparison.Ordinal)
            && !email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
        if (!valid)
        {
            errors.Add(field, "invalid_email", "Enter a valid email address.");
            return null;
        }
        return email;
    }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>
    /// The most code points one counted character may hold. Database length checks allow this many code points per
    /// character of the validated limit (migration <c>202612153202</c>), so they stay a backstop and never refuse text that
    /// validation accepted. Real text stays far below: an emoji family sequence has 7 code points, a letter with
    /// several accents 3 or 4.
    /// </summary>
    public const int MaxCodePointsPerCharacter = 16;

    /// <summary>
    /// Counts user-perceived characters (text elements), so accents and emoji count once. Every text limit uses it.
    /// Text that stacks more than <see cref="MaxCodePointsPerCharacter"/> code points on a character on average counts
    /// as its code points divided by that number instead, so no validated text can exceed a database length check.
    /// </summary>
    public static int CountCharacters(string value)
    {
        var elements = new StringInfo(value).LengthInTextElements;
        var codePoints = value.EnumerateRunes().Count();
        return Math.Max(elements, (codePoints + MaxCodePointsPerCharacter - 1) / MaxCodePointsPerCharacter);
    }
}
