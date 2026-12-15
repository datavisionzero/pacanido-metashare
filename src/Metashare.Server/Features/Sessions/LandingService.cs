using Metashare.Core.Documents;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Access;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Documents;
using Metashare.Server.Features.Members;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Sessions;

public sealed record LandingDocumentView(string Kind, string Title, int Revision);

/// <summary>Public totals. Only the totals an Administrator selected are present.</summary>
public sealed record LandingCountsView(int? Videos, int? People, int? Studios, int? Members);

/// <summary>
/// What signed-out visitors see beyond the share's name, logo, and registration link: by default nothing. The
/// documents registration requires are always listed, because anyone registering must be able to read them.
/// </summary>
public sealed record LandingView(
    string? Description,
    IReadOnlyList<LandingDocumentView> Documents,
    LandingCountsView? Counts,
    IReadOnlyList<LandingDocumentView> RegistrationDocuments);

public sealed record PendingAcknowledgmentView(string Kind, string Title, int Revision, string Restriction);

/// <summary>
/// What currently limits the signed-in member. <paramref name="Restriction"/> is <c>none</c>, <c>read_only</c>, or
/// <c>full</c>; <paramref name="LimitedTo"/> names the step a limited session must complete, such as
/// <c>email_verification_required</c>, <c>two_factor_enrollment_required</c>, <c>acknowledgment_required</c>, or
/// <c>deletion_pending</c>, or is null. <paramref name="DeletionFinalAt"/> is set while a deletion is pending.
/// </summary>
public sealed record AccessStateView(
    string Restriction,
    bool EmailVerificationRequired,
    IReadOnlyList<PendingAcknowledgmentView> PendingAcknowledgments,
    string? LimitedTo,
    bool TwoFactorEnrollmentRequired = false,
    DateTimeOffset? DeletionFinalAt = null);

/// <summary>Builds the landing data and the member's access state for <c>GET /api/web/bootstrap</c>.</summary>
public sealed class LandingService(MetashareDbContext db, AcknowledgmentState acknowledgments)
{
    public async Task<LandingView> GetLandingAsync(ShareSettingsSnapshot settings, CancellationToken cancellationToken)
    {
        var published = await db.Set<CommunityDocumentEntity>().AsNoTracking()
            .Where(d => d.PublishedRevision != null)
            .Select(d => new { d.Kind, d.RequiredForRegistration, Revision = d.PublishedRevision!.Value })
            .ToListAsync(cancellationToken);

        string? description = null;
        if (settings.Get(ShareSettings.LandingShowDescription)
            && published.FirstOrDefault(d => d.Kind == DocumentKind.CommunityDescription) is { } descriptionDocument)
        {
            description = await db.Set<DocumentRevisionEntity>().AsNoTracking()
                .Where(r => r.Kind == DocumentKind.CommunityDescription && r.Revision == descriptionDocument.Revision)
                .Select(r => r.Body)
                .SingleAsync(cancellationToken);
        }

        var selected = settings.Get(ShareSettings.LandingDocuments)
            .Select(k => DocumentKinds.TryParse(k, out var kind) ? kind : (DocumentKind?)null)
            .OfType<DocumentKind>()
            .ToHashSet();
        var documents = published.Where(d => selected.Contains(d.Kind)).OrderBy(d => d.Kind)
            .Select(d => new LandingDocumentView(d.Kind.ToWire(), d.Kind.Title(), d.Revision)).ToList();
        var registration = published.Where(d => d.RequiredForRegistration).OrderBy(d => d.Kind)
            .Select(d => new LandingDocumentView(d.Kind.ToWire(), d.Kind.Title(), d.Revision)).ToList();

        var counts = settings.Get(ShareSettings.LandingCounts);
        LandingCountsView? countsView = null;
        if (counts.Length > 0)
        {
            // The same totals as the community home: published records and active members.
            var types = new[] { "video", "person", "studio" };
            var totals = await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => r.State == RecordStates.Published && types.Contains(r.Type))
                .GroupBy(r => r.Type)
                .Select(g => new { Type = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Type, g => g.Count, cancellationToken);
            int? members = counts.Contains(LandingCounts.Members)
                ? await db.Set<MemberEntity>().CountAsync(m => m.Status == MemberStatus.Active, cancellationToken)
                : null;
            countsView = new LandingCountsView(
                counts.Contains(LandingCounts.Videos) ? totals.GetValueOrDefault("video") : null,
                counts.Contains(LandingCounts.People) ? totals.GetValueOrDefault("person") : null,
                counts.Contains(LandingCounts.Studios) ? totals.GetValueOrDefault("studio") : null,
                members);
        }
        return new LandingView(description, documents, countsView, registration);
    }

    public async Task<AccessStateView> GetAccessAsync(RequestActor current, CancellationToken cancellationToken)
    {
        var pending = current.Member is { } member ? await acknowledgments.PendingAsync(member, cancellationToken) : [];
        return new AccessStateView(
            DocumentRules.Strictest(pending).ToWire(),
            current.Restriction?.Code == RestrictionCodes.EmailVerification,
            [.. pending.Select(p => new PendingAcknowledgmentView(p.Kind.ToWire(), p.Kind.Title(), p.CurrentRevision, p.Restriction.ToWire()))],
            current.Restriction?.Code,
            current.Restriction?.Code == RestrictionCodes.TwoFactorEnrollment,
            current.Member?.Status == MemberStatus.DeletionPending ? current.Member.DeletionDueAt : null);
    }

    /// <summary>The bootstrap's <c>nextStep</c> for a session limited by a restriction.</summary>
    public static string? NextStepFor(AccessDenial? restriction) => restriction?.Code switch
    {
        RestrictionCodes.TwoFactorEnrollment => "two_factor_enrollment",
        RestrictionCodes.EmailVerification => "email_verification",
        RestrictionCodes.Acknowledgment => "acknowledgment",
        RestrictionCodes.DeletionPending => "deletion_pending",
        _ => null,
    };
}
