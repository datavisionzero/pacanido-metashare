using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Notifications;

public sealed class NotificationPreferenceEntity
{
    public Guid MemberId { get; set; }

    public string Type { get; set; } = "";

    public string Delivery { get; set; } = NotificationDelivery.InApp;

    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreferenceEntity>
{
    public void Configure(EntityTypeBuilder<NotificationPreferenceEntity> builder)
    {
        builder.ToTable("notification_preferences");
        builder.HasKey(p => new { p.MemberId, p.Type });
    }
}

/// <summary>
/// One member's daily email summary for one day. The primary key lets exactly one dispatcher claim it; the dispatcher
/// writes it with SQL, and the mapping keeps the schema check and backups aware of the table.
/// </summary>
public sealed class NotificationDigestEntity
{
    public Guid MemberId { get; set; }

    public DateOnly DigestDay { get; set; }

    public string State { get; set; } = "";

    public int ItemCount { get; set; }

    public DateTimeOffset ClaimedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

internal sealed class NotificationDigestConfiguration : IEntityTypeConfiguration<NotificationDigestEntity>
{
    public void Configure(EntityTypeBuilder<NotificationDigestEntity> builder)
    {
        builder.ToTable("notification_digests");
        builder.HasKey(d => new { d.MemberId, d.DigestDay });
    }
}

/// <summary>One notification type on the settings page with the member's current delivery.</summary>
public sealed record NotificationTypeSetting(string Type, string Label, string Delivery, string DefaultDelivery, bool HasDeadline);

/// <summary>
/// The member's delivery settings. <c>emailAvailable</c> is false while SMTP is off or the share collects no addresses;
/// <c>emailVerified</c> is false while the member has no verified address. Email goes out only when both are true; the
/// stored choices stay and apply again once they are.
/// </summary>
public sealed record NotificationSettingsView(
    bool EmailAvailable,
    bool EmailVerified,
    string DigestTime,
    IReadOnlyList<NotificationTypeSetting> Types);

public sealed record UpdateNotificationSettingsRequest(IReadOnlyDictionary<string, string>? Types);

/// <summary>Per-type delivery settings: in-app only, immediate email, or the daily digest (decision record 0028).</summary>
public sealed class NotificationPreferenceService(MetashareDbContext db, ShareSettingsStore settings, TimeProvider clock)
{
    public async Task<NotificationSettingsView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var snapshot = await settings.GetAsync(cancellationToken);
        var stored = await LoadAsync(actor.MemberId, cancellationToken);
        return new NotificationSettingsView(
            EmailAvailable(snapshot),
            member.Email is not null && member.EmailVerifiedAt is not null,
            NotificationEmailDispatcher.DigestTimeOfDay.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC",
            [.. NotificationTypes.All.Where(t => t.AppliesTo(member.Role)).Select(t =>
                new NotificationTypeSetting(t.Key, t.Label, stored.GetValueOrDefault(t.Key, t.DefaultDelivery), t.DefaultDelivery, t.HasDeadline))]);
    }

    public async Task<NotificationSettingsView> UpdateAsync(Actor actor, UpdateNotificationSettingsRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var errors = new FieldErrors();
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, delivery) in request.Types ?? new Dictionary<string, string>())
        {
            var type = NotificationTypes.Find(key);
            if (type is null || !type.AppliesTo(member.Role))
            {
                errors.Add($"types.{key}", "unknown_type", "This notification type does not exist for your role.");
            }
            else if (!NotificationDelivery.IsValid(delivery))
            {
                errors.Add($"types.{key}", "invalid_delivery", "Choose In-app only, Immediate email, or Daily digest.");
            }
            else
            {
                changes[key] = delivery;
            }
        }
        errors.ThrowIfAny();
        if (changes.Values.Any(d => d != NotificationDelivery.InApp))
        {
            var snapshot = await settings.GetAsync(cancellationToken);
            if (!EmailAvailable(snapshot))
            {
                throw new MetashareException(ErrorKind.Conflict, "email_unavailable", "Email delivery is not configured on this share. Notifications arrive in the app.");
            }
            if (member.Email is null || member.EmailVerifiedAt is null)
            {
                throw new MetashareException(ErrorKind.Conflict, "email_not_verified", "Verify an email address in your account before choosing email delivery.");
            }
        }
        var now = clock.GetUtcNow();
        foreach (var (key, delivery) in changes)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO notification_preferences (member_id, type, delivery, updated_at) VALUES ({actor.MemberId}, {key}, {delivery}, {now})
                ON CONFLICT (member_id, type) DO UPDATE SET delivery = EXCLUDED.delivery, updated_at = EXCLUDED.updated_at
                """, cancellationToken);
        }
        return await GetAsync(actor, cancellationToken);
    }

    /// <summary>The stored choices of a member by type.</summary>
    public async Task<Dictionary<string, string>> LoadAsync(Guid memberId, CancellationToken cancellationToken) =>
        await db.Set<NotificationPreferenceEntity>().AsNoTracking().Where(p => p.MemberId == memberId)
            .ToDictionaryAsync(p => p.Type, p => p.Delivery, StringComparer.Ordinal, cancellationToken);

    /// <summary>The delivery of a kind for a member, from the stored choices. Kinds without a type stay in the app.</summary>
    public static string DeliveryOf(string kind, IReadOnlyDictionary<string, string> stored) =>
        NotificationTypes.OfKind(kind) is { } type ? stored.GetValueOrDefault(type.Key, type.DefaultDelivery) : NotificationDelivery.InApp;

    /// <summary>Whether the share can email notices: SMTP is configured and the email policy collects addresses.</summary>
    public static bool EmailAvailable(ShareSettingsSnapshot snapshot) => ShareSettings.EmailRecoveryAvailable(snapshot);
}
