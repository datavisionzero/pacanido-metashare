using System.Text.Json.Nodes;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// Reads share settings inside a write transaction with <c>FOR SHARE</c>, so a concurrent settings change (which
/// locks its rows <c>FOR UPDATE</c>) either commits first and is seen, or waits until this write commits.
/// </summary>
public static class LockedSettings
{
    public static async Task<ShareSettingsSnapshot> ReadAsync(MetashareDbContext db, IReadOnlyCollection<ShareSetting> settings, CancellationToken cancellationToken)
    {
        var keys = settings.Select(s => s.Key).ToArray();
        var rows = await db.Set<ShareSettingEntity>()
            .FromSql($"SELECT * FROM share_settings WHERE key = ANY({keys}) FOR SHARE")
            .AsNoTracking().ToListAsync(cancellationToken);
        return new ShareSettingsSnapshot(rows.ToDictionary(r => r.Key, r => JsonNode.Parse(r.Value), StringComparer.Ordinal));
    }
}
