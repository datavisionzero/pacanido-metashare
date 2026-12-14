using System.Text.Json.Nodes;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Settings;

public sealed class ShareSettingEntity
{
    public string Key { get; set; } = "";

    /// <summary>The JSON value as text, stored as <c>jsonb</c>.</summary>
    public string Value { get; set; } = "null";

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}

internal sealed class ShareSettingEntityConfiguration : IEntityTypeConfiguration<ShareSettingEntity>
{
    public void Configure(EntityTypeBuilder<ShareSettingEntity> builder)
    {
        builder.ToTable("share_settings");
        builder.HasKey(s => s.Key);
        builder.Property(s => s.Value).HasColumnType("jsonb");
    }
}

/// <summary>
/// Reads and writes typed share settings (see <see cref="ShareSettings"/>). <c>ApplyAsync</c> returns the
/// before and after value of every setting that actually changed, ready for the administration audit log.
/// </summary>
public sealed class ShareSettingsStore(MetashareDbContext db, TimeProvider clock)
{
    public async Task<ShareSettingsSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        var rows = await db.Set<ShareSettingEntity>().AsNoTracking().ToListAsync(cancellationToken);
        return new ShareSettingsSnapshot(rows.ToDictionary(r => r.Key, r => JsonNode.Parse(r.Value), StringComparer.Ordinal));
    }

    /// <summary>
    /// Locks every stored setting until the caller's transaction ends, so a change validated against other settings
    /// cannot race with a concurrent change of those settings. Call inside a transaction before reading.
    /// </summary>
    public async Task LockAllAsync(CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlRawAsync("SELECT key FROM share_settings ORDER BY key FOR UPDATE", cancellationToken);

    /// <summary>
    /// Writes the changes. Call inside the caller's transaction; existing rows are locked so concurrent changes of the
    /// same setting serialize and each sees the latest before value.
    /// </summary>
    public Task<IReadOnlyList<SettingChange>> ApplyAsync(ShareSettingsChanges changes, Guid? changedBy, CancellationToken cancellationToken) =>
        ApplyAsync(changes.Values, changedBy, cancellationToken);

    /// <summary>Writes already validated JSON values by key. See <see cref="ApplyAsync(ShareSettingsChanges, Guid?, CancellationToken)"/>.</summary>
    public async Task<IReadOnlyList<SettingChange>> ApplyAsync(IReadOnlyDictionary<string, JsonNode?> values, Guid? changedBy, CancellationToken cancellationToken)
    {
        var keys = values.Keys.ToArray();
        var existing = await db.Set<ShareSettingEntity>()
            .FromSql($"SELECT * FROM share_settings WHERE key = ANY({keys}) FOR UPDATE")
            .ToDictionaryAsync(r => r.Key, StringComparer.Ordinal, cancellationToken);
        var now = clock.GetUtcNow();
        var result = new List<SettingChange>();
        foreach (var (key, after) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
        {
            var afterText = after?.ToJsonString() ?? "null";
            existing.TryGetValue(key, out var row);
            var before = row is null ? null : JsonNode.Parse(row.Value);
            if (row is not null && JsonNode.DeepEquals(before, after))
            {
                continue;
            }
            if (row is null)
            {
                db.Add(new ShareSettingEntity { Key = key, Value = afterText, UpdatedAt = now, UpdatedBy = changedBy });
            }
            else
            {
                row.Value = afterText;
                row.UpdatedAt = now;
                row.UpdatedBy = changedBy;
            }
            result.Add(new SettingChange(key, before, after?.DeepClone()));
        }
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }
}
