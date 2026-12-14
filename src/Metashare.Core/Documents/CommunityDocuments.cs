using Metashare.Core.Accounts;
using Metashare.Core.Errors;

namespace Metashare.Core.Documents;

/// <summary>The five community documents an Administrator can write and publish.</summary>
public enum DocumentKind
{
    CommunityDescription,
    CommunityRules,
    ContributionGuidelines,
    PrivacyPolicy,
    LegalNotice,
}

public static class DocumentKinds
{
    public static readonly IReadOnlyList<DocumentKind> All = Enum.GetValues<DocumentKind>();

    public static string ToWire(this DocumentKind kind) => kind switch
    {
        DocumentKind.CommunityDescription => "community_description",
        DocumentKind.CommunityRules => "community_rules",
        DocumentKind.ContributionGuidelines => "contribution_guidelines",
        DocumentKind.PrivacyPolicy => "privacy_policy",
        DocumentKind.LegalNotice => "legal_notice",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Title(this DocumentKind kind) => kind switch
    {
        DocumentKind.CommunityDescription => "Community Description",
        DocumentKind.CommunityRules => "Community Rules",
        DocumentKind.ContributionGuidelines => "Contribution Guidelines",
        DocumentKind.PrivacyPolicy => "Privacy Policy",
        DocumentKind.LegalNotice => "Legal Notice",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static bool TryParse(string? value, out DocumentKind kind)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToWire(), value, StringComparison.Ordinal))
            {
                kind = candidate;
                return true;
            }
        }
        kind = default;
        return false;
    }
}

/// <summary>
/// What a published revision asks of members who joined before it. Ordered by strictness, so the strictest pending
/// request is the maximum.
/// </summary>
public enum AcknowledgmentRestriction
{
    /// <summary>No acknowledgment requested, for example after a spelling fix.</summary>
    None = 0,

    /// <summary>Members keep read access and the Metadata Source API but cannot make changes until they acknowledge.</summary>
    ReadOnly = 1,

    /// <summary>Members lose catalog access in the web app and both APIs but can sign in, read, and acknowledge.</summary>
    Full = 2,
}

/// <summary>A published revision that asked existing members for an acknowledgment.</summary>
public sealed record AcknowledgmentRequest(DocumentKind Kind, int Revision, AcknowledgmentRestriction Restriction, DateTimeOffset PublishedAt);

/// <summary>A document the member still has to acknowledge, with the strictest restriction of its open requests.</summary>
public sealed record PendingAcknowledgment(DocumentKind Kind, int CurrentRevision, AcknowledgmentRestriction Restriction);

/// <summary>Pure rules for community documents and acknowledgments.</summary>
public static class DocumentRules
{
    public const int MaxBodyLength = 100_000;

    /// <summary>Validates a Markdown body: at most 100,000 characters after trimming, never truncated.</summary>
    public static string ValidateBody(string? body, string field, FieldErrors errors)
    {
        var trimmed = body?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            errors.Add(field, "required", "Enter the document text.");
        }
        else if (AccountRules.CountCharacters(trimmed) > MaxBodyLength)
        {
            errors.Add(field, "length", $"Use at most {MaxBodyLength:N0} characters for a community document.");
        }
        return trimmed;
    }

    public static string ToWire(this AcknowledgmentRestriction restriction) => restriction switch
    {
        AcknowledgmentRestriction.None => "none",
        AcknowledgmentRestriction.ReadOnly => "read_only",
        AcknowledgmentRestriction.Full => "full",
        _ => throw new ArgumentOutOfRangeException(nameof(restriction)),
    };

    public static bool TryParseRestriction(string? value, out AcknowledgmentRestriction restriction)
    {
        foreach (var candidate in Enum.GetValues<AcknowledgmentRestriction>())
        {
            if (string.Equals(candidate.ToWire(), value, StringComparison.Ordinal))
            {
                restriction = candidate;
                return true;
            }
        }
        restriction = default;
        return false;
    }

    /// <summary>
    /// The documents a member still has to acknowledge. A request applies to members who joined before the revision was
    /// published. It is satisfied only by an acknowledgment of that revision or a later one, so an older acknowledgment
    /// never satisfies a new request.
    /// </summary>
    /// <param name="memberCreatedAt">When the member joined.</param>
    /// <param name="requests">Published revisions with a restriction other than <see cref="AcknowledgmentRestriction.None"/>.</param>
    /// <param name="acknowledged">The highest revision the member acknowledged per document.</param>
    /// <param name="currentRevisions">The current published revision per document.</param>
    public static IReadOnlyList<PendingAcknowledgment> Pending(
        DateTimeOffset memberCreatedAt,
        IEnumerable<AcknowledgmentRequest> requests,
        IReadOnlyDictionary<DocumentKind, int> acknowledged,
        IReadOnlyDictionary<DocumentKind, int> currentRevisions)
    {
        return
        [
            .. requests
                .Where(r => r.Restriction != AcknowledgmentRestriction.None
                    && r.PublishedAt > memberCreatedAt
                    && acknowledged.GetValueOrDefault(r.Kind) < r.Revision)
                .GroupBy(r => r.Kind)
                .Select(g => new PendingAcknowledgment(
                    g.Key,
                    currentRevisions.TryGetValue(g.Key, out var current) ? current : g.Max(r => r.Revision),
                    g.Max(r => r.Restriction)))
                .OrderBy(p => p.Kind),
        ];
    }

    /// <summary>With several pending acknowledgments, the strictest restriction applies.</summary>
    public static AcknowledgmentRestriction Strictest(IEnumerable<PendingAcknowledgment> pending) =>
        pending.Select(p => p.Restriction).DefaultIfEmpty(AcknowledgmentRestriction.None).Max();
}
