using Metashare.Core.Errors;
using Metashare.Server.Features.Members;

namespace Metashare.Server.Features.Access;

/// <summary>
/// Marks a <c>/api/web</c> endpoint that a limited session may reach, for example while a member must verify their
/// email address or acknowledge a document under full restriction. Every other endpoint refuses such a session.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class AllowWhileRestrictedAttribute : Attribute;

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
