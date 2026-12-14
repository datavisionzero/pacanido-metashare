using Metashare.Core.Errors;
using Metashare.Server.Features.Members;

namespace Metashare.Server.Features.Access;

/// <summary>
/// Marks a <c>/api/web</c> endpoint that a limited session may reach, for example while a member must verify their
/// email address or acknowledge a document under full restriction. Every other endpoint refuses such a session.
/// An exclusive restriction, such as a pending account deletion, reaches only endpoints that name its code in
/// <paramref name="exclusiveCodes"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class AllowWhileRestrictedAttribute(params string[] exclusiveCodes) : Attribute
{
    public IReadOnlyList<string> ExclusiveCodes { get; } = exclusiveCodes;

    /// <summary>Whether a session limited by <paramref name="restriction"/> may reach the endpoint.</summary>
    public bool Allows(AccessDenial restriction) => !restriction.Exclusive || ExclusiveCodes.Contains(restriction.Code);
}

/// <summary>Restriction codes that limit a web session, as <c>/api/web/bootstrap</c> reports them in <c>access.limitedTo</c>.</summary>
public static class RestrictionCodes
{
    public const string EmailVerification = "email_verification_required";
    public const string TwoFactorEnrollment = "two_factor_enrollment_required";
    public const string DeletionPending = "deletion_pending";
    public const string Acknowledgment = "acknowledgment_required";
}

/// <summary>
/// Marks an unsafe endpoint that stays available while a write check blocks the member's changes: signing out,
/// acknowledging documents, and regaining access to the account.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class ExemptFromWriteChecksAttribute : Attribute;

/// <summary>Runs every registered <see cref="IMemberWriteCheck"/> and throws the first denial.</summary>
public sealed class MemberWriteGate(IEnumerable<IMemberWriteCheck> checks)
{
    private readonly IMemberWriteCheck[] _checks = [.. checks];

    public async ValueTask<AccessDenial?> EvaluateAsync(MemberEntity member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var check in _checks)
        {
            if (await check.CheckAsync(member, now, cancellationToken) is { } denial)
            {
                return denial;
            }
        }
        return null;
    }

    /// <summary>Throws when any write check refuses the member's changes.</summary>
    public async ValueTask EnsureAllowedAsync(MemberEntity member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await EvaluateAsync(member, now, cancellationToken) is { } denial)
        {
            throw new MetashareException(denial.Kind, denial.Code, denial.Message);
        }
    }
}
