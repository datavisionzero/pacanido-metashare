using Metashare.Core.Documents;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Documents;

/// <summary>
/// Computes which documents a member still has to acknowledge, from current data on every request. The result is
/// cached for the request, because the access gate and the write gate both ask.
/// </summary>
public sealed class AcknowledgmentState(MetashareDbContext db)
{
    private readonly Dictionary<Guid, IReadOnlyList<PendingAcknowledgment>> _cache = [];

    public async Task<IReadOnlyList<PendingAcknowledgment>> PendingAsync(MemberEntity member, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(member.Id, out var cached))
        {
            return cached;
        }
        var createdAt = member.CreatedAt;
        var requests = await db.Set<DocumentRevisionEntity>().AsNoTracking()
            .Where(r => r.Acknowledgment != AcknowledgmentRestriction.None && r.PublishedAt > createdAt)
            .Select(r => new { r.Kind, r.Revision, r.Acknowledgment, r.PublishedAt })
            .ToListAsync(cancellationToken);
        IReadOnlyList<PendingAcknowledgment> pending = [];
        if (requests.Count > 0)
        {
            var acknowledged = await db.Set<DocumentAcknowledgmentEntity>().AsNoTracking()
                .Where(a => a.MemberId == member.Id)
                .GroupBy(a => a.Kind)
                .Select(g => new { Kind = g.Key, Revision = g.Max(a => a.Revision) })
                .ToDictionaryAsync(a => a.Kind, a => a.Revision, cancellationToken);
            var current = await db.Set<CommunityDocumentEntity>().AsNoTracking()
                .Where(d => d.PublishedRevision != null)
                .ToDictionaryAsync(d => d.Kind, d => d.PublishedRevision!.Value, cancellationToken);
            pending = DocumentRules.Pending(
                createdAt,
                requests.Select(r => new AcknowledgmentRequest(r.Kind, r.Revision, r.Acknowledgment, r.PublishedAt)),
                acknowledged,
                current);
        }
        _cache[member.Id] = pending;
        return pending;
    }

    public void Invalidate(Guid memberId) => _cache.Remove(memberId);

    public static readonly string Code = "acknowledgment_required";
}

/// <summary>Full restriction: the member keeps a limited web session to read and acknowledge, and both APIs refuse.</summary>
public sealed class FullAcknowledgmentRestrictionCheck(AcknowledgmentState state) : IMemberAccessCheck
{
    public int Order => 200;

    public async ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken)
    {
        var pending = await state.PendingAsync(context.Member, cancellationToken);
        return DocumentRules.Strictest(pending) == AcknowledgmentRestriction.Full
            ? new AccessDenial(ErrorKind.Forbidden, AcknowledgmentState.Code,
                "Read and acknowledge the updated community documents to regain access.", LimitedSession: true)
            : null;
    }
}

/// <summary>Any pending acknowledgment blocks the member's changes until they acknowledge.</summary>
public sealed class AcknowledgmentWriteCheck(AcknowledgmentState state) : IMemberWriteCheck
{
    public async ValueTask<AccessDenial?> CheckAsync(MemberEntity member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var pending = await state.PendingAsync(member, cancellationToken);
        return pending.Count > 0
            ? new AccessDenial(ErrorKind.Forbidden, AcknowledgmentState.Code,
                "Acknowledge the updated community documents before making changes.")
            : null;
    }
}
