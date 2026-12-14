using Metashare.Core.Security;

namespace Metashare.Core.ApiKeys;

/// <summary>
/// A personal API key in the form <c>mshr_&lt;key id&gt;_&lt;secret&gt;</c>. The key ID is lowercase alphanumeric and
/// locates the stored row; the secret carries 256 random bits and is stored only as its SHA-256 hash.
/// </summary>
public sealed record ApiKeyToken(string KeyId, string Secret)
{
    public const string Prefix = "mshr_";
    public const int KeyIdLength = 16;
    public const int MaxLength = 200;

    public static ApiKeyToken Generate() => new(Secrets.NewId(KeyIdLength), Secrets.NewToken(32));

    public override string ToString() => $"{Prefix}{KeyId}_{Secret}";

    public static bool TryParse(string? value, out ApiKeyToken token)
    {
        token = null!;
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        var rest = value.AsSpan(Prefix.Length);
        var separator = rest.IndexOf('_');
        if (separator != KeyIdLength)
        {
            return false;
        }
        var keyId = rest[..separator];
        var secret = rest[(separator + 1)..];
        foreach (var c in keyId)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9')))
            {
                return false;
            }
        }
        if (secret.Length < 32)
        {
            return false;
        }
        foreach (var c in secret)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }
        token = new ApiKeyToken(keyId.ToString(), secret.ToString());
        return true;
    }
}
