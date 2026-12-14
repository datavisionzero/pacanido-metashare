using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Documents;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Notifications;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Documents;

public sealed record DocumentSummaryView(
    string Kind,
    string Title,
    int Revision,
    DateTimeOffset PublishedAt,
    bool RequiredForRegistration,
    int? AcknowledgedRevision,
    string? PendingRestriction);

public sealed record DocumentListView(IReadOnlyList<DocumentSummaryView> Items);

public sealed record DocumentView(string Kind, string Title, int Revision, DateTimeOffset PublishedAt, bool RequiredForRegistration, string Body);

public sealed record AcknowledgeRequest(int? Revision);

public sealed record AcknowledgedView(string Kind, int Revision, DateTimeOffset AcknowledgedAt, string Restriction);

public sealed record DraftView(string Body, int Version, DateTimeOffset UpdatedAt);

public sealed record RevisionSummaryView(int Revision, DateTimeOffset PublishedAt, string Acknowledgment);

public sealed record AdminDocumentSummaryView(string Kind, string Title, bool RequiredForRegistration, int? PublishedRevision, bool HasDraft, int DraftVersion);

public sealed record AdminDocumentListView(IReadOnlyList<AdminDocumentSummaryView> Items);

public sealed record AdminDocumentView(
    string Kind,
    string Title,
    bool RequiredForRegistration,
    int DraftVersion,
    DraftView? Draft,
    DocumentView? Published,
    IReadOnlyList<RevisionSummaryView> Revisions);

public sealed record SaveDraftRequest(string? Body, int? Version);

public sealed record PublishRequest(string? Body, int? DraftVersion, string? Acknowledgment);

public sealed record DocumentSettingsRequest(bool? RequiredForRegistration);

public sealed record PublishedView(string Kind, int Revision, string Acknowledgment, int MembersAsked);

/// <summary>A document a person must acknowledge to complete registration.</summary>
public sealed record RegistrationDocument(DocumentKind Kind, int Revision);

/// <summary>
/// Community documents: Administrators edit drafts and publish numbered revisions; members read the current revisions
/// and acknowledge them. Visitors read the documents selected for the landing page and every document that registration
/// requires. Publishing a revision that asks for acknowledgment notifies every member who joined before it.
/// </summary>
public sealed class DocumentService(
    MetashareDbContext db,
    TimeProvider clock,
    ShareSettingsStore settings,
    AcknowledgmentState acknowledgments,
    AuditLog audit,
    INotifier notifier)
{
    public const string NotificationKind = "document_acknowledgment_required";

    public async Task<DocumentListView> ListAsync(Actor? actor, MemberEntity? member, CancellationToken cancellationToken)
    {
        var visible = await VisibleKindsAsync(actor, cancellationToken);
        var rows = await db.Set<CommunityDocumentEntity>().AsNoTracking()
            .Where(d => d.PublishedRevision != null)
            .Join(db.Set<DocumentRevisionEntity>(), d => new { d.Kind, Revision = d.PublishedRevision!.Value }, r => new { r.Kind, r.Revision },
                (d, r) => new { d.Kind, d.RequiredForRegistration, r.Revision, r.PublishedAt })
            .ToListAsync(cancellationToken);
        Dictionary<DocumentKind, int> acknowledged = [];
        IReadOnlyList<PendingAcknowledgment> pending = [];
        if (member is not null)
        {
            acknowledged = await db.Set<DocumentAcknowledgmentEntity>().AsNoTracking()
                .Where(a => a.MemberId == member.Id)
                .GroupBy(a => a.Kind)
                .Select(g => new { Kind = g.Key, Revision = g.Max(a => a.Revision) })
                .ToDictionaryAsync(a => a.Kind, a => a.Revision, cancellationToken);
            pending = await acknowledgments.PendingAsync(member, cancellationToken);
        }
        return new DocumentListView([.. rows
            .Where(r => visible(r.Kind, r.RequiredForRegistration))
            .OrderBy(r => r.Kind)
            .Select(r => new DocumentSummaryView(
                r.Kind.ToWire(),
                r.Kind.Title(),
                r.Revision,
                r.PublishedAt,
                r.RequiredForRegistration,
                acknowledged.TryGetValue(r.Kind, out var a) ? a : null,
                pending.FirstOrDefault(p => p.Kind == r.Kind)?.Restriction.ToWire()))]);
    }

    public async Task<DocumentView> GetAsync(Actor? actor, string kindText, CancellationToken cancellationToken)
    {
        var kind = ParseKind(kindText);
        var visible = await VisibleKindsAsync(actor, cancellationToken);
        var document = await db.Set<CommunityDocumentEntity>().AsNoTracking().SingleAsync(d => d.Kind == kind, cancellationToken);
        if (document.PublishedRevision is not { } revision || !visible(kind, document.RequiredForRegistration))
        {
            throw NotPublished();
        }
        var row = await db.Set<DocumentRevisionEntity>().AsNoTracking().SingleAsync(r => r.Kind == kind && r.Revision == revision, cancellationToken);
        return new DocumentView(kind.ToWire(), kind.Title(), row.Revision, row.PublishedAt, document.RequiredForRegistration, row.Body);
    }

    /// <summary>Records that the member read the current revision. An older revision number is refused.</summary>
    public async Task<AcknowledgedView> AcknowledgeAsync(Actor actor, MemberEntity member, string kindText, int? revision, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var kind = ParseKind(kindText);
        var current = await db.Set<CommunityDocumentEntity>().AsNoTracking()
            .Where(d => d.Kind == kind).Select(d => d.PublishedRevision).SingleAsync(cancellationToken)
            ?? throw NotPublished();
        if (revision is null)
        {
            throw MetashareException.Validation([new FieldError("revision", "required", "Name the revision you read.")]);
        }
        if (revision != current)
        {
            throw new MetashareException(ErrorKind.Conflict, "revision_outdated", "A newer revision of this document was published. Read it and acknowledge again.")
            {
                Details = new Dictionary<string, object?> { ["currentRevision"] = current },
            };
        }
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO document_acknowledgments (member_id, kind, revision, acknowledged_at)
            VALUES ({member.Id}, {kind.ToWire()}, {current}, {now})
            ON CONFLICT DO NOTHING
            """, cancellationToken);
        acknowledgments.Invalidate(member.Id);
        var remaining = await acknowledgments.PendingAsync(member, cancellationToken);
        return new AcknowledgedView(kind.ToWire(), current, now, DocumentRules.Strictest(remaining).ToWire());
    }

    /// <summary>The documents registration requires, with their current revisions.</summary>
    public async Task<IReadOnlyList<RegistrationDocument>> RegistrationRequirementsAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Set<CommunityDocumentEntity>().AsNoTracking()
            .Where(d => d.RequiredForRegistration && d.PublishedRevision != null)
            .Select(d => new { d.Kind, Revision = d.PublishedRevision!.Value })
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Kind).Select(r => new RegistrationDocument(r.Kind, r.Revision))];
    }

    // ----- Administration -----

    public async Task<AdminDocumentListView> AdminListAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var rows = await db.Set<CommunityDocumentEntity>().AsNoTracking().ToListAsync(cancellationToken);
        return new AdminDocumentListView([.. rows.OrderBy(d => d.Kind).Select(d => new AdminDocumentSummaryView(
            d.Kind.ToWire(), d.Kind.Title(), d.RequiredForRegistration, d.PublishedRevision, d.DraftBody is not null, d.DraftVersion))]);
    }

    public async Task<AdminDocumentView> AdminGetAsync(Actor actor, string kindText, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var kind = ParseKind(kindText);
        var document = await db.Set<CommunityDocumentEntity>().AsNoTracking().SingleAsync(d => d.Kind == kind, cancellationToken);
        var revisions = await db.Set<DocumentRevisionEntity>().AsNoTracking()
            .Where(r => r.Kind == kind)
            .OrderByDescending(r => r.Revision)
            .Select(r => new { r.Revision, r.PublishedAt, r.Acknowledgment })
            .ToListAsync(cancellationToken);
        DocumentView? published = null;
        if (document.PublishedRevision is { } current)
        {
            var row = await db.Set<DocumentRevisionEntity>().AsNoTracking().SingleAsync(r => r.Kind == kind && r.Revision == current, cancellationToken);
            published = new DocumentView(kind.ToWire(), kind.Title(), row.Revision, row.PublishedAt, document.RequiredForRegistration, row.Body);
        }
        return new AdminDocumentView(
            kind.ToWire(),
            kind.Title(),
            document.RequiredForRegistration,
            document.DraftVersion,
            document.DraftBody is null ? null : new DraftView(document.DraftBody, document.DraftVersion, document.DraftUpdatedAt!.Value),
            published,
            [.. revisions.Select(r => new RevisionSummaryView(r.Revision, r.PublishedAt, r.Acknowledgment.ToWire()))]);
    }

    public async Task<DocumentView> AdminGetRevisionAsync(Actor actor, string kindText, int revision, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var kind = ParseKind(kindText);
        var required = await db.Set<CommunityDocumentEntity>().AsNoTracking().Where(d => d.Kind == kind).Select(d => d.RequiredForRegistration).SingleAsync(cancellationToken);
        var row = await db.Set<DocumentRevisionEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Kind == kind && r.Revision == revision, cancellationToken)
            ?? throw MetashareException.NotFound("revision_not_found", "This revision does not exist.");
        return new DocumentView(kind.ToWire(), kind.Title(), row.Revision, row.PublishedAt, required, row.Body);
    }

    /// <summary>Saves the draft. The version guards against overwriting another Administrator's newer draft.</summary>
    public async Task<DraftView> SaveDraftAsync(Actor actor, string kindText, SaveDraftRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var kind = ParseKind(kindText);
        var errors = new FieldErrors();
        var body = DocumentRules.ValidateBody(request.Body, "body", errors);
        if (request.Version is null)
        {
            errors.Add("version", "required", "Send the draft version you edited.");
        }
        errors.ThrowIfAny();
        var now = clock.GetUtcNow();
        var updated = await db.Set<CommunityDocumentEntity>()
            .Where(d => d.Kind == kind && d.DraftVersion == request.Version)
            .ExecuteUpdateAsync(u => u
                .SetProperty(d => d.DraftBody, body)
                .SetProperty(d => d.DraftVersion, d => d.DraftVersion + 1)
                .SetProperty(d => d.DraftUpdatedAt, now)
                .SetProperty(d => d.DraftUpdatedBy, actor.MemberId), cancellationToken);
        if (updated != 1)
        {
            throw DraftChanged();
        }
        return new DraftView(body, request.Version!.Value + 1, now);
    }

    public async Task DiscardDraftAsync(Actor actor, string kindText, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var kind = ParseKind(kindText);
        await db.Set<CommunityDocumentEntity>()
            .Where(d => d.Kind == kind && d.DraftBody != null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(d => d.DraftBody, (string?)null)
                .SetProperty(d => d.DraftVersion, d => d.DraftVersion + 1)
                .SetProperty(d => d.DraftUpdatedAt, clock.GetUtcNow())
                .SetProperty(d => d.DraftUpdatedBy, actor.MemberId), cancellationToken);
    }

    /// <summary>
    /// Publishes the draft, or the given body, as the next revision. The acknowledgment choice applies to members who
    /// joined before this moment; they are notified. The publisher's own acknowledgment is recorded.
    /// </summary>
    public async Task<PublishedView> PublishAsync(Actor actor, string kindText, PublishRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var kind = ParseKind(kindText);
        var errors = new FieldErrors();
        var restriction = AcknowledgmentRestriction.None;
        if (request.Acknowledgment is not null && !DocumentRules.TryParseRestriction(request.Acknowledgment, out restriction))
        {
            errors.Add("acknowledgment", "invalid_value", "Choose none, read_only, or full.");
        }
        string? body = null;
        if (request.Body is not null)
        {
            body = DocumentRules.ValidateBody(request.Body, "body", errors);
        }
        errors.ThrowIfAny();

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var document = await db.Set<CommunityDocumentEntity>()
            .FromSql($"SELECT * FROM community_documents WHERE kind = {kind.ToWire()} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (body is null)
        {
            if (document.DraftBody is null)
            {
                throw new MetashareException(ErrorKind.Conflict, "draft_missing", "Save a draft or send the text to publish.");
            }
            if (request.DraftVersion is not null && request.DraftVersion != document.DraftVersion)
            {
                throw DraftChanged();
            }
            body = document.DraftBody;
        }

        var previous = document.PublishedRevision;
        var revision = (previous ?? 0) + 1;
        db.Add(new DocumentRevisionEntity
        {
            Kind = kind,
            Revision = revision,
            Body = body,
            Acknowledgment = restriction,
            PublishedAt = now,
            PublishedBy = actor.MemberId,
        });
        document.PublishedRevision = revision;
        document.DraftBody = null;
        document.DraftVersion++;
        document.DraftUpdatedAt = now;
        document.DraftUpdatedBy = actor.MemberId;
        document.UpdatedAt = now;
        // Save the revision first: the acknowledgment refers to it, and EF Core does not order unrelated inserts.
        await db.SaveChangesAsync(cancellationToken);
        db.Add(new DocumentAcknowledgmentEntity { MemberId = actor.MemberId, Kind = kind, Revision = revision, AcknowledgedAt = now });

        var asked = 0;
        if (restriction != AcknowledgmentRestriction.None)
        {
            var recipients = await db.Set<MemberEntity>().AsNoTracking()
                .Where(m => m.Status == MemberStatus.Active && m.CreatedAt < now && m.Id != actor.MemberId)
                .Select(m => m.Id)
                .ToListAsync(cancellationToken);
            foreach (var memberId in recipients)
            {
                notifier.Notify(memberId, NotificationKind, "document", kind.ToWire(), new { revision, restriction = restriction.ToWire() });
            }
            asked = recipients.Count;
        }
        audit.Administration(AuditActions.DocumentPublished, AuditActor.From(actor), "document", kind.ToWire(),
            [new AuditChange("revision", previous is null ? null : JsonValue.Create(previous.Value), JsonValue.Create(revision))],
            new { acknowledgment = restriction.ToWire() });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PublishedView(kind.ToWire(), revision, restriction.ToWire(), asked);
    }

    public async Task<AdminDocumentSummaryView> UpdateSettingsAsync(Actor actor, string kindText, DocumentSettingsRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var kind = ParseKind(kindText);
        if (request.RequiredForRegistration is not { } required)
        {
            throw MetashareException.Validation([new FieldError("requiredForRegistration", "required", "Choose whether registration requires this document.")]);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var document = await db.Set<CommunityDocumentEntity>()
            .FromSql($"SELECT * FROM community_documents WHERE kind = {kind.ToWire()} FOR UPDATE")
            .SingleAsync(cancellationToken);
        if (document.RequiredForRegistration != required)
        {
            audit.Administration(AuditActions.DocumentSettingsChanged, AuditActor.From(actor), "document", kind.ToWire(),
                [new AuditChange("requiredForRegistration", JsonValue.Create(document.RequiredForRegistration), JsonValue.Create(required))]);
            document.RequiredForRegistration = required;
            document.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return new AdminDocumentSummaryView(kind.ToWire(), kind.Title(), document.RequiredForRegistration, document.PublishedRevision,
            document.DraftBody is not null, document.DraftVersion);
    }

    /// <summary>
    /// Members read every published document. Visitors read the documents selected for the landing page (including
    /// the Community Description when shown) and every document registration requires.
    /// </summary>
    private async Task<Func<DocumentKind, bool, bool>> VisibleKindsAsync(Actor? actor, CancellationToken cancellationToken)
    {
        if (actor is not null)
        {
            return (_, _) => true;
        }
        var snapshot = await settings.GetAsync(cancellationToken);
        var selected = PublicKinds(snapshot);
        return (kind, required) => required || selected.Contains(kind);
    }

    public static HashSet<DocumentKind> PublicKinds(ShareSettingsSnapshot snapshot)
    {
        var kinds = new HashSet<DocumentKind>();
        foreach (var text in snapshot.Get(ShareSettings.LandingDocuments))
        {
            if (DocumentKinds.TryParse(text, out var kind))
            {
                kinds.Add(kind);
            }
        }
        if (snapshot.Get(ShareSettings.LandingShowDescription))
        {
            kinds.Add(DocumentKind.CommunityDescription);
        }
        return kinds;
    }

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
    }

    private static DocumentKind ParseKind(string text) =>
        DocumentKinds.TryParse(text, out var kind) ? kind : throw MetashareException.NotFound("document_not_found", "This community document does not exist.");

    private static MetashareException NotPublished() =>
        MetashareException.NotFound("document_not_published", "This document is not published or not available to you.");

    private static MetashareException DraftChanged() =>
        new(ErrorKind.Conflict, "draft_changed", "The draft changed since you opened it. Reload it to see the latest text.");
}
