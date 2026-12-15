using System.Security.Cryptography;
using System.Text;
using Metashare.Core.Members;

namespace Metashare.Core.Accounts;

/// <summary>Which roles must use two-factor authentication. Members outside the required roles can always opt in.</summary>
public enum TwoFactorPolicy
{
    /// <summary>No role must use 2FA. The default.</summary>
    Optional,

    /// <summary>Moderators and Administrators.</summary>
    PrivilegedAccounts,

    /// <summary>Trusted Contributors, Moderators, and Administrators.</summary>
    TrustedAccounts,

    /// <summary>Every member, including Readers and Contributors.</summary>
    AllAccounts,
}

public static class TwoFactorRules
{
    /// <summary>Whether the share's policy makes 2FA mandatory for a role.</summary>
    public static bool RequiredFor(TwoFactorPolicy policy, Role role) => policy switch
    {
        TwoFactorPolicy.Optional => false,
        TwoFactorPolicy.PrivilegedAccounts => role >= Role.Moderator,
        TwoFactorPolicy.TrustedAccounts => role >= Role.TrustedContributor,
        TwoFactorPolicy.AllAccounts => true,
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown policy."),
    };

    /// <summary>
    /// Whether a member must enroll before regular access: the policy covers their role, or an emergency recovery reset
    /// their authenticator, and no factor is active.
    /// </summary>
    public static bool EnrollmentRequired(TwoFactorPolicy policy, Role role, bool enrolled, bool resetRequired) =>
        !enrolled && (resetRequired || RequiredFor(policy, role));

    /// <summary>Whether the member may switch 2FA off themselves.</summary>
    public static bool MayDisable(TwoFactorPolicy policy, Role role, bool resetRequired) =>
        !resetRequired && !RequiredFor(policy, role);
}

/// <summary>
/// Single-use codes that members write down: personal password recovery codes, 2FA backup codes, and the temporary
/// recovery code an Administrator issues. A code has about 78 random bits in four groups such as <c>ABCD-EFGH-JKMN-PQRS</c>.
/// Input is compared without regard to case, spaces, or hyphens. Only the SHA-256 of the canonical form is stored.
/// </summary>
public static class AccountCodes
{
    /// <summary>Unambiguous letters and digits: no 0, 1, I, L, O, or U.</summary>
    public const string Alphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";

    public const int Groups = 4;
    public const int GroupLength = 4;

    /// <summary>Codes in a newly generated set of recovery or backup codes.</summary>
    public const int SetSize = 10;

    public static string New()
    {
        var raw = RandomNumberGenerator.GetString(Alphabet, Groups * GroupLength);
        return Format(raw);
    }

    public static IReadOnlyList<string> NewSet(int count = SetSize) => [.. Enumerable.Range(0, count).Select(_ => New())];

    /// <summary>The canonical form of typed input, or null when it cannot be a code.</summary>
    public static string? Normalize(string? input)
    {
        if (input is null || input.Length > 64)
        {
            return null;
        }
        var raw = new string([.. input.Where(c => c is not (' ' or '-' or '\t')).Select(char.ToUpperInvariant)]);
        return raw.Length == Groups * GroupLength && raw.All(c => Alphabet.Contains(c, StringComparison.Ordinal)) ? Format(raw) : null;
    }

    /// <summary>The stored verifier of a code in canonical form.</summary>
    public static byte[] Hash(string canonical) => SHA256.HashData(Encoding.UTF8.GetBytes("metashare-code:" + canonical));

    private static string Format(string raw) =>
        string.Join('-', Enumerable.Range(0, Groups).Select(i => raw.Substring(i * GroupLength, GroupLength)));
}

/// <summary>An Administrator as the last-Administrator rule sees them.</summary>
public sealed record AdministratorState(Guid MemberId, bool Active);

/// <summary>The rules for role changes and for keeping an active Administrator.</summary>
public static class MembershipRules
{
    /// <summary>
    /// Whether the share still has an active Administrator after <paramref name="target"/> stops being one. Evaluate
    /// it with the latest state when the change takes effect.
    /// </summary>
    public static bool KeepsActiveAdministrator(IEnumerable<AdministratorState> administrators, Guid target) =>
        administrators.Any(a => a.Active && a.MemberId != target);

    /// <summary>
    /// Whether an actor may set a member's role. Only Administrators manage roles, so only they grant Trusted
    /// Contributor, Moderator, or Administrator.
    /// </summary>
    public static bool MayAssign(Role actorRole, Role newRole) =>
        actorRole == Role.Administrator && Enum.IsDefined(newRole);

    /// <summary>Whether a role change removes Administrator rights and therefore needs the last-Administrator check.</summary>
    public static bool RemovesAdministrator(Role previous, Role next) => previous == Role.Administrator && next != Role.Administrator;
}
