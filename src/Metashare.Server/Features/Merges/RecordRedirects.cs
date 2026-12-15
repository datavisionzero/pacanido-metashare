using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Merges;

/// <summary>
/// One merge of two published duplicates (decision record 0020). The retired record keeps its row with state
/// <c>retired</c>; <see cref="CurrentId"/> is where its ID resolves now and follows later merges of the survivor.
/// <see cref="Details"/> holds the comparison, the choices, and copies of both documents for 30 days.
/// </summary>
public sealed class RecordMergeEntity
{
    public Guid Id { get; set; }

    public string RecordType { get; set; } = "";

    public string SurvivorId { get; set; } = "";

    public string RetiredId { get; set; } = "";

    public string CurrentId { get; set; } = "";

    public Guid? MergedBy { get; set; }

    public DateTimeOffset MergedAt { get; set; }

    public string Reason { get; set; } = "";

    /// <summary>The survivor's revision written by the merge, or its unchanged revision when its document stayed the same.</summary>
    public int SurvivorRevision { get; set; }

    /// <summary>The detailed merge data as JSON, or null once it expired.</summary>
    public string? Details { get; set; }

    public DateTimeOffset? DetailsExpiredAt { get; set; }
}

internal sealed class RecordMergeEntityConfiguration : IEntityTypeConfiguration<RecordMergeEntity>
{
    public void Configure(EntityTypeBuilder<RecordMergeEntity> builder)
    {
        builder.ToTable("record_merges");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Details).HasColumnType("jsonb");
    }
}

/// <summary>
/// Resolves retired record IDs to the records they were merged into. Every reader that accepts a record ID from a
/// member or a client uses it: record pages, search by exact ID (web and Metadata Source API), proposals that link to
/// a retired ID, and restoration of an old revision.
/// </summary>
public sealed class RecordRedirects(MetashareDbContext db)
{
    /// <summary>The surviving record ID for each given ID that was retired by a merge.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ResolveAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
        var array = ids.Distinct(StringComparer.Ordinal).ToArray();
        return await db.Set<RecordMergeEntity>().AsNoTracking()
            .Where(m => array.Contains(m.RetiredId))
            .ToDictionaryAsync(m => m.RetiredId, m => m.CurrentId, StringComparer.Ordinal, cancellationToken);
    }

    /// <summary>The surviving record ID of a retired ID, or null when the ID was never retired by a merge.</summary>
    public async Task<string?> ResolveAsync(string id, CancellationToken cancellationToken) =>
        await db.Set<RecordMergeEntity>().AsNoTracking().Where(m => m.RetiredId == id).Select(m => m.CurrentId).SingleOrDefaultAsync(cancellationToken);
}
