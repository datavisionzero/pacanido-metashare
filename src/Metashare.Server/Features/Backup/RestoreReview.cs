using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Setup;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Metashare.Server.Features.Backup;

/// <summary>
/// Whether the share is in the review state after a restore. The state is read from <c>setup_state</c>. Once the share
/// is known to be open the answer is cached, because only <c>backup restore</c> can start a review, and it runs while
/// the server is stopped. During a review every check reads the row again, so a reopening by another instance applies
/// at once.
/// </summary>
public sealed class RestoreReviewState(NpgsqlDataSource dataSource)
{
    private volatile bool _knownOpen;

    public async ValueTask<bool> IsUnderReviewAsync(CancellationToken cancellationToken)
    {
        if (_knownOpen)
        {
            return false;
        }
        await using var command = dataSource.CreateCommand("SELECT restore_review_since IS NOT NULL FROM setup_state WHERE id = 1");
        var underReview = await command.ExecuteScalarAsync(cancellationToken) is true;
        if (!underReview)
        {
            _knownOpen = true;
        }
        return underReview;
    }

    internal void MarkOpen() => _knownOpen = true;
}

/// <summary>
/// After a restore only Administrators have access: other members can neither sign in nor use a web session or an API
/// key until an Administrator reopens the share. Because the access gate also decides whether an author is restricted,
/// automatic approvals of other members' submissions wait for the reopening as well.
/// </summary>
public sealed class RestoreReviewCheck(RestoreReviewState state) : IMemberAccessCheck
{
    public const string Code = "share_under_review";

    public int Order => 5;

    public async ValueTask<AccessDenial?> CheckAsync(MemberAccessContext context, CancellationToken cancellationToken)
    {
        if (context.Member.Role == Role.Administrator || !await state.IsUnderReviewAsync(cancellationToken))
        {
            return null;
        }
        return Denial();
    }

    public static AccessDenial Denial() => new(ErrorKind.Forbidden, Code,
        "The share was restored from a backup. Only Administrators can sign in until an Administrator reopens the share.", EndSession: true);
}

/// <summary>The review state as the Administrators' web app shows it.</summary>
/// <remarks><see cref="ApiKeysKept"/> is the number of API keys the most recent restore kept (0 when it revoked them), null without a restore.</remarks>
public sealed record RestoreReviewView(bool UnderReview, DateTimeOffset? Since, DateTimeOffset? LastRestoredAt, DateTimeOffset? BackupCreatedAt, long? ApiKeysKept);

/// <summary>Reports the review state and lets an Administrator reopen the share for all members.</summary>
public sealed class RestoreReviewService(MetashareDbContext db, TimeProvider clock, AuditLog audit, RestoreReviewState state)
{
    public async Task<RestoreReviewView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var row = await db.Set<SetupStateEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, cancellationToken);
        return new RestoreReviewView(row?.RestoreReviewSince is not null, row?.RestoreReviewSince, row?.LastRestoredAt, row?.RestoredBackupCreatedAt, row?.RestoredApiKeysKept);
    }

    /// <summary>
    /// Ends the review state. A conditional update makes a second Administrator's simultaneous reopening fail with
    /// <c>not_under_review</c> instead of writing a second audit entry.
    /// </summary>
    public async Task<RestoreReviewView> ReopenAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var since = await db.Set<SetupStateEntity>().AsNoTracking().Where(s => s.Id == 1).Select(s => s.RestoreReviewSince).SingleOrDefaultAsync(cancellationToken);
        var updated = await db.Set<SetupStateEntity>()
            .Where(s => s.Id == 1 && s.RestoreReviewSince != null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RestoreReviewSince, (DateTimeOffset?)null).SetProperty(s => s.UpdatedAt, now), cancellationToken);
        if (updated != 1)
        {
            throw new MetashareException(ErrorKind.Conflict, "not_under_review", "The share is not in the review state after a restore.");
        }
        audit.Administration(AuditActions.ShareReopenedAfterRestore, AuditActor.From(actor), "share", null, details: new { reviewSince = since });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        state.MarkOpen();
        return await GetAsync(actor, cancellationToken);
    }

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        if (actor.Role != Role.Administrator)
        {
            throw MetashareException.Forbidden("Only Administrators can review a restored share.");
        }
    }
}
