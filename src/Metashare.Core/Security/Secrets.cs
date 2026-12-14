using System.Security.Cryptography;
using System.Text;

namespace Metashare.Core.Security;

/// <summary>Random tokens and their stored verifiers. The database keeps only verifiers, never the token itself.</summary>
public static class Secrets
{
    private const string Base32Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const string IdAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>A URL-safe token with the given number of random bytes (32 bytes give 256 bits).</summary>
    public static string NewToken(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    /// <summary>A lowercase alphanumeric identifier, safe in URLs and key strings.</summary>
    public static string NewId(int length = 16) => RandomNumberGenerator.GetString(IdAlphabet, length);

    /// <summary>A human-friendly code in groups, for example <c>ABCDE-FGHJK-LMNPQ-RSTUV</c>, about 100 bits.</summary>
    public static string NewGroupedCode(int groups = 4, int groupLength = 5)
    {
        var parts = Enumerable.Range(0, groups).Select(_ => RandomNumberGenerator.GetString(Base32Alphabet, groupLength));
        return string.Join('-', parts);
    }

    /// <summary>The SHA-256 verifier of a high-entropy token.</summary>
    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>Compares a token with a stored verifier in constant time.</summary>
    public static bool Matches(string token, byte[]? verifier) =>
        verifier is not null && CryptographicOperations.FixedTimeEquals(Hash(token), verifier);

    public static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
