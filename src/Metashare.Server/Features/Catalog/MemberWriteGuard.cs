using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// The single re-check of the acting member inside every write transaction of the catalog and contribution
/// services. It locks the member row, so a concurrent role change, suspension, or deletion waits for the write or the
/// write sees its result; checks that the account is active and that the current role still grants each permission
/// (through an API key also within the key's scopes); and runs every registered <see cref="IMemberWriteCheck"/>.
/// Callers lock the member before any catalog row, which keeps the lock order fixed. Returns the actor with the
/// current role, so decisions such as direct publication use the locked state.
/// </summary>
public sealed class MemberWriteGuard(MetashareDbContext db, TimeProvider clock, IEnumerable<IMemberWriteCheck> checks)
{
    public async Task<(Actor Actor, MemberEntity Member)> LockAsync(Actor actor, IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The member re-check must run inside the write transaction.");
        }
        // FOR NO KEY UPDATE also serializes a member's own concurrent writes, which the limits on unpublished work need.
        var member = await db.Set<MemberEntity>()
            .FromSql($"SELECT * FROM members WHERE id = {actor.MemberId} FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.Unauthenticated();
        if (member.Status != MemberStatus.Active)
        {
            throw new MetashareException(ErrorKind.Forbidden, "account_inactive", "This account cannot be used at the moment.");
        }
        var current = actor with { Role = member.Role };
        foreach (var permission in permissions)
        {
            current.Require(permission);
        }
        var now = clock.GetUtcNow();
        foreach (var check in checks)
        {
            if (await check.CheckAsync(member, now, cancellationToken) is { } denial)
            {
                throw denial.ToException();
            }
        }
        return (current, member);
    }
}
