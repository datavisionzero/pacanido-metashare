using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Images;

public sealed record ShareLogoView(bool Present, int? Width = null, int? Height = null, DateTimeOffset? UpdatedAt = null);

/// <summary>
/// The share's public logo. It lives in the database as optimized WebP, so it works without object storage, survives
/// switching artwork off, and is part of every backup. Anyone may fetch it; only Administrators change it.
/// </summary>
public sealed class ShareLogoService(MetashareDbContext db, TimeProvider clock, ImageProcessor processor, AuditLog audit)
{
    public const string ChangedAction = AuditActions.ShareLogoChanged;
    public const string RemovedAction = AuditActions.ShareLogoRemoved;

    public async Task<ShareLogoView> SetAsync(Actor actor, Stream body, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var input = await ImageStore.ReadBodyAsync(body, cancellationToken);
        var processed = await processor.ProcessAsync(input, ImageRules.ShareLogo, null, cancellationToken);
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO share_logo (id, content, sha256, width, height, updated_at, updated_by)
            VALUES (1, {processed.Optimized}, {processed.Sha256}, {processed.Width}, {processed.Height}, {now}, {actor.MemberId})
            ON CONFLICT (id) DO UPDATE SET content = EXCLUDED.content, sha256 = EXCLUDED.sha256, width = EXCLUDED.width,
                height = EXCLUDED.height, updated_at = EXCLUDED.updated_at, updated_by = EXCLUDED.updated_by
            """, cancellationToken);
        audit.Administration(ChangedAction, AuditActor.From(actor), "share_logo", "logo", details: new { width = processed.Width, height = processed.Height });
        await db.SaveChangesAsync(cancellationToken);
        return new ShareLogoView(true, processed.Width, processed.Height, now);
    }

    public async Task RemoveAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        if (await db.Set<ShareLogoEntity>().Where(l => l.Id == 1).ExecuteDeleteAsync(cancellationToken) > 0)
        {
            audit.Administration(RemovedAction, AuditActor.From(actor), "share_logo", "logo");
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public Task<bool> ExistsAsync(CancellationToken cancellationToken) => db.Set<ShareLogoEntity>().AnyAsync(l => l.Id == 1, cancellationToken);

    public Task<ShareLogoEntity?> GetAsync(CancellationToken cancellationToken) =>
        db.Set<ShareLogoEntity>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == 1, cancellationToken);

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
    }
}

/// <summary>The moderation state of one use.</summary>
public sealed record ImageVisibilityView(string Id, string Purpose, bool Hidden, DateTimeOffset? HiddenAt, string? Reason);

/// <summary>A request to hide or reveal one use. A reason is required when hiding.</summary>
public sealed record ImageVisibilityRequest(bool? Hidden, string? Reason);

/// <summary>
/// Hides and reveals single image uses for the content-report workflow (decision record 0017). Hiding one use leaves
/// every other use of the same file untouched: its old URL answers 404 for members while the other use still works.
/// Reviewers moderate catalog artwork; profile pictures are routed to Administrators who manage members. Every change
/// is audited.
/// </summary>
public sealed class ImageModerationService(MetashareDbContext db, TimeProvider clock, AuditLog audit)
{
    public const string HiddenAction = AuditActions.ImageHidden;
    public const string RevealedAction = AuditActions.ImageRevealed;
    public const int MaxReasonLength = 2000;

    public async Task<ImageVisibilityView> SetVisibilityAsync(Actor actor, string id, ImageVisibilityRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        // Members who moderate no images learn nothing, whatever they send: not even whether the request was valid.
        if (!actor.Can(Permission.ReviewSubmissions) && !actor.Can(Permission.ManageMembers))
        {
            throw ImageDelivery.NotFound();
        }
        if (request.Hidden is not { } hide)
        {
            throw MetashareException.Validation([new FieldError("hidden", "required", "Say whether the image should be hidden.")]);
        }
        var reason = request.Reason?.Trim();
        if (hide && string.IsNullOrEmpty(reason))
        {
            throw MetashareException.Validation([new FieldError("reason", "required", "Give a reason for hiding the image.")]);
        }
        if (reason is not null && AccountRules.CountCharacters(reason) > MaxReasonLength)
        {
            throw MetashareException.Validation([new FieldError("reason", "length", $"Use at most {MaxReasonLength:N0} characters.")]);
        }
        if (!ImageIds.IsValid(id))
        {
            throw ImageDelivery.NotFound();
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var use = await db.Set<ImageUseEntity>().FromSql($"SELECT * FROM image_uses WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(cancellationToken);
        if (use is null || !actor.Can(PermissionFor(use.Purpose)))
        {
            // Members who may not moderate this use learn nothing about it.
            throw use is null || !actor.Can(Permission.ReviewSubmissions) && !actor.Can(Permission.ManageMembers) ? ImageDelivery.NotFound() : MetashareException.Forbidden();
        }
        if (use.IsHidden != hide || hide && use.HiddenReason != reason)
        {
            use.HiddenAt = hide ? clock.GetUtcNow() : null;
            use.HiddenBy = hide ? actor.MemberId : null;
            use.HiddenReason = hide ? reason : null;
            audit.Administration(hide ? HiddenAction : RevealedAction, AuditActor.From(actor), "image", use.Id,
                details: new { purpose = use.Purpose, reason });
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new ImageVisibilityView(use.Id, use.Purpose, use.IsHidden, use.HiddenAt, use.HiddenReason);
    }

    /// <summary>The hidden uses among the given IDs, for read paths that must leave them out.</summary>
    public static async Task<IReadOnlySet<string>> HiddenAmongAsync(MetashareDbContext db, IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
        var list = ids.ToArray();
        return (await db.Set<ImageUseEntity>().AsNoTracking().Where(u => list.Contains(u.Id) && u.HiddenAt != null).Select(u => u.Id).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static Permission PermissionFor(string purpose) => purpose == ImagePurposes.Profile ? Permission.ManageMembers : Permission.ReviewSubmissions;
}
