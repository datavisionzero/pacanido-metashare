using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.HashIndex;

/// <summary>The single row that says where the hash index journal stands (decision record 0049).</summary>
public sealed class HashIndexStateEntity
{
    public short Id { get; set; }

    /// <summary>Changes whenever the whole journal is rebuilt. A token of another generation is expired.</summary>
    public Guid Generation { get; set; }

    public long Sequence { get; set; }

    /// <summary>The oldest sequence that can still be read.</summary>
    public long FloorSequence { get; set; }

    public bool Stale { get; set; }

    /// <summary>What made the journal stale: <c>migration</c>, or the application name of the connection.</summary>
    public string? StaleSource { get; set; }

    public DateTimeOffset? RebuiltAt { get; set; }
}

/// <summary>The item of one video for a range of sequence numbers. The current row has no <see cref="ToSeq"/>.</summary>
public sealed class HashIndexItemEntity
{
    public string VideoId { get; set; } = "";

    public long FromSeq { get; set; }

    public long? ToSeq { get; set; }

    /// <summary>The visible versions as a JSON array, stored as <c>jsonb</c>.</summary>
    public string Versions { get; set; } = "[]";

    public DateTimeOffset? ClosedAt { get; set; }
}

/// <summary>A video that an open transaction touched. A row never outlives its transaction.</summary>
public sealed class HashIndexPendingEntity
{
    public long Xid { get; set; }

    public string VideoId { get; set; } = "";
}

internal sealed class HashIndexEntityConfiguration :
    IEntityTypeConfiguration<HashIndexStateEntity>,
    IEntityTypeConfiguration<HashIndexItemEntity>,
    IEntityTypeConfiguration<HashIndexPendingEntity>
{
    public void Configure(EntityTypeBuilder<HashIndexStateEntity> builder)
    {
        builder.ToTable("hash_index_state");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
    }

    public void Configure(EntityTypeBuilder<HashIndexItemEntity> builder)
    {
        builder.ToTable("hash_index_items");
        builder.HasKey(i => new { i.VideoId, i.FromSeq });
        builder.Property(i => i.Versions).HasColumnType("jsonb");
    }

    public void Configure(EntityTypeBuilder<HashIndexPendingEntity> builder)
    {
        builder.ToTable("hash_index_pending");
        builder.HasKey(p => new { p.Xid, p.VideoId });
    }
}
