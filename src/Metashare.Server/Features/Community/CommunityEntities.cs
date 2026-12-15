using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Community;

/// <summary>An announcement by an Administrator for all signed-in members.</summary>
public sealed class AnnouncementEntity
{
    public Guid Id { get; set; }

    public Guid AuthorId { get; set; }

    public string Title { get; set; } = "";

    public string Body { get; set; } = "";

    public DateTimeOffset PublishedAt { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}

/// <summary>A private conversation between the Administrators and one member.</summary>
public sealed class AdminConversationEntity
{
    public Guid Id { get; set; }

    /// <summary>The member the Administrators contacted.</summary>
    public Guid MemberId { get; set; }

    public string Subject { get; set; } = "";

    public Guid? StartedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastMessageAt { get; set; }
}

public sealed class AdminMessageEntity
{
    public Guid Id { get; set; }

    public Guid ConversationId { get; set; }

    /// <summary>The writer: the member or an Administrator. Null never occurs for a live row; see the deletion rules.</summary>
    public Guid? AuthorId { get; set; }

    /// <summary>Whether the member wrote it, as opposed to an Administrator.</summary>
    public bool FromMember { get; set; }

    public string Body { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The optional onboarding checklist of a member.</summary>
public sealed class OnboardingProgressEntity
{
    public Guid MemberId { get; set; }

    public string[] StepsDone { get; set; } = [];

    public DateTimeOffset? DismissedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class CommunityEntityConfiguration :
    IEntityTypeConfiguration<AnnouncementEntity>,
    IEntityTypeConfiguration<AdminConversationEntity>,
    IEntityTypeConfiguration<AdminMessageEntity>,
    IEntityTypeConfiguration<OnboardingProgressEntity>
{
    public void Configure(EntityTypeBuilder<AnnouncementEntity> builder)
    {
        builder.ToTable("announcements");
        builder.HasKey(a => a.Id);
    }

    public void Configure(EntityTypeBuilder<AdminConversationEntity> builder)
    {
        builder.ToTable("admin_conversations");
        builder.HasKey(c => c.Id);
    }

    public void Configure(EntityTypeBuilder<AdminMessageEntity> builder)
    {
        builder.ToTable("admin_messages");
        builder.HasKey(m => m.Id);
    }

    public void Configure(EntityTypeBuilder<OnboardingProgressEntity> builder)
    {
        builder.ToTable("onboarding_progress");
        builder.HasKey(o => o.MemberId);
    }
}
