using Metashare.Core.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Documents;

/// <summary>One of the five community documents with its registration requirement, current revision, and draft.</summary>
public sealed class CommunityDocumentEntity
{
    public DocumentKind Kind { get; set; }

    public bool RequiredForRegistration { get; set; }

    public int? PublishedRevision { get; set; }

    public string? DraftBody { get; set; }

    public int DraftVersion { get; set; }

    public DateTimeOffset? DraftUpdatedAt { get; set; }

    public Guid? DraftUpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An immutable published revision and what it asks of members who joined before it.</summary>
public sealed class DocumentRevisionEntity
{
    public DocumentKind Kind { get; set; }

    public int Revision { get; set; }

    public string Body { get; set; } = "";

    public AcknowledgmentRestriction Acknowledgment { get; set; }

    public DateTimeOffset PublishedAt { get; set; }

    public Guid? PublishedBy { get; set; }
}

public sealed class DocumentAcknowledgmentEntity
{
    public Guid MemberId { get; set; }

    public DocumentKind Kind { get; set; }

    public int Revision { get; set; }

    public DateTimeOffset AcknowledgedAt { get; set; }
}

internal sealed class CommunityDocumentEntityConfiguration : IEntityTypeConfiguration<CommunityDocumentEntity>
{
    public void Configure(EntityTypeBuilder<CommunityDocumentEntity> builder)
    {
        builder.ToTable("community_documents");
        builder.HasKey(d => d.Kind);
        builder.Property(d => d.Kind).HasConversion(DocumentConversions.Kind);
    }
}

internal sealed class DocumentRevisionEntityConfiguration : IEntityTypeConfiguration<DocumentRevisionEntity>
{
    public void Configure(EntityTypeBuilder<DocumentRevisionEntity> builder)
    {
        builder.ToTable("community_document_revisions");
        builder.HasKey(r => new { r.Kind, r.Revision });
        builder.Property(r => r.Kind).HasConversion(DocumentConversions.Kind);
        builder.Property(r => r.Acknowledgment).HasConversion(DocumentConversions.Restriction);
    }
}

internal sealed class DocumentAcknowledgmentEntityConfiguration : IEntityTypeConfiguration<DocumentAcknowledgmentEntity>
{
    public void Configure(EntityTypeBuilder<DocumentAcknowledgmentEntity> builder)
    {
        builder.ToTable("document_acknowledgments");
        builder.HasKey(a => new { a.MemberId, a.Kind, a.Revision });
        builder.Property(a => a.Kind).HasConversion(DocumentConversions.Kind);
    }
}

internal static class DocumentConversions
{
    public static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DocumentKind, string> Kind =
        new(k => k.ToWire(), s => ParseKind(s));

    public static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<AcknowledgmentRestriction, string> Restriction =
        new(r => r.ToWire(), s => ParseRestriction(s));

    private static DocumentKind ParseKind(string value) =>
        DocumentKinds.TryParse(value, out var kind) ? kind : throw new FormatException("Unknown document kind.");

    private static AcknowledgmentRestriction ParseRestriction(string value) =>
        DocumentRules.TryParseRestriction(value, out var restriction) ? restriction : throw new FormatException("Unknown acknowledgment restriction.");
}
