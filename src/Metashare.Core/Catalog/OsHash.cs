using Metashare.Core.Members;

namespace Metashare.Core.Catalog;

/// <summary>The OpenSubtitles hash, the only supported video file hash.</summary>
public static class OsHash
{
    public const string Algorithm = "oshash";
    public const int Length = 16;

    /// <summary>Exactly 16 lowercase hexadecimal digits. Uppercase input is invalid, never silently converted.</summary>
    public static bool IsValid(string? value)
    {
        if (value is null || value.Length != Length)
        {
            return false;
        }
        foreach (var c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>The confidence of a published OSHash match in the Metadata Source API.</summary>
public enum MatchConfidence
{
    Exact,
    Probable,
}

public static class MatchConfidenceRules
{
    /// <summary>
    /// A match is exact when its independent confirmations meet the share's threshold (default 0), or when its supplier
    /// was a Trusted Contributor, Moderator, or Administrator at submission. Otherwise it is probable.
    /// </summary>
    public static MatchConfidence For(Role supplierRoleAtSubmission, int confirmations, int minimumConfirmations) =>
        supplierRoleAtSubmission >= Role.TrustedContributor || confirmations >= minimumConfirmations
            ? MatchConfidence.Exact
            : MatchConfidence.Probable;

    public static string ToWire(this MatchConfidence confidence) =>
        confidence == MatchConfidence.Exact ? "exact" : "probable";
}
