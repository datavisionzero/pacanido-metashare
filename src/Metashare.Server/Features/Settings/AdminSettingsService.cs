using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Email;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Setup;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Settings;

public sealed record SettingView(string Key, string Description, JsonNode? Value, JsonNode? Default, bool Secret, bool? IsSet);

public sealed record SettingsGroupView(string Id, string Title, IReadOnlyList<SettingView> Settings);

public sealed record EmailStatusView(bool DeliveryConfigured, bool DeliveryTested);

public sealed record SettingsView(
    IReadOnlyList<SettingsGroupView> Groups,
    IReadOnlyList<SettingWarning> Warnings,
    EmailStatusView Email,
    IReadOnlyList<string>? Changed = null);

public sealed record UpdateSettingsRequest(JsonObject? Values);

public sealed record TestEmailRequest(string? Recipient);

public sealed record TestEmailResult(bool Delivered, string Recipient);

/// <summary>
/// Administration of share settings. Every change is validated per setting and across settings with all registered
/// <see cref="IShareSettingsRule"/> implementations against the latest stored values, written in one transaction, and
/// audited with before and after values. Secrets are stored encrypted and audited without values.
/// </summary>
public sealed class AdminSettingsService(
    MetashareDbContext db,
    ShareSettingsStore store,
    IEnumerable<SettingsGroup> groups,
    IEnumerable<IShareSettingsRule> rules,
    SetupEnvironmentProvider environment,
    EmailDelivery email,
    AuditLog audit,
    IEnumerable<IShareSettingsChangeHandler> changeHandlers)
{
    private readonly SettingsGroup[] _groups = [.. groups.OrderBy(g => g.Order).ThenBy(g => g.Id, StringComparer.Ordinal)];
    private readonly IShareSettingsRule[] _rules = [.. rules];

    public async Task<SettingsView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var snapshot = await store.GetAsync(cancellationToken);
        return ViewOf(snapshot, null);
    }

    public async Task<SettingsView> UpdateAsync(Actor actor, UpdateSettingsRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        if (request.Values is not { Count: > 0 } values)
        {
            throw MetashareException.Validation([new FieldError("values", "required", "Choose at least one setting to change.")]);
        }

        // Parse and validate each value before touching the database.
        var errors = new FieldErrors();
        var parsed = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var secrets = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, node) in values)
        {
            var group = _groups.FirstOrDefault(g => g.Settings.Any(s => s.Key == key));
            var setting = group?.Settings.First(s => s.Key == key);
            if (group is null || setting is null)
            {
                errors.Add(key, "unknown_setting", "This setting does not exist or cannot be changed here.");
                continue;
            }
            if (group.IsSecret(key))
            {
                if (node is not null && (node is not JsonValue v || !v.TryGetValue<string>(out _)))
                {
                    errors.Add(key, "invalid_value", "Enter the secret as text, or null to remove it.");
                    continue;
                }
                secrets[key] = node?.GetValue<string>() is { Length: > 0 } secret ? secret : null;
                continue;
            }
            if (setting.ParseSubmitted(node, out var normalized) is { } error)
            {
                errors.Add(key, "invalid_value", error);
                continue;
            }
            parsed[key] = normalized;
        }
        errors.ThrowIfAny();

        // Each new secret is encrypted once, so the delivery test below and the stored value share one fingerprint.
        var protectedSecrets = secrets.ToDictionary(p => p.Key, p => p.Value is null ? null : email.Protect(p.Value), StringComparer.Ordinal);
        var testedFingerprint = await TestChangedDeliveryAsync(actor, parsed, secrets, protectedSecrets, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await store.LockAllAsync(cancellationToken);
        var current = await store.GetAsync(cancellationToken);
        WithSecrets(current, parsed, secrets, protectedSecrets);
        if (testedFingerprint is not null && ShareSettings.SmtpFingerprint(ShareSettingsRules.Apply(current, parsed)) == testedFingerprint)
        {
            // Recorded only if the settings that delivered are still the ones being saved; otherwise the rules refuse.
            parsed[ShareSettings.SmtpTestedFingerprint.Key] = JsonValue.Create(testedFingerprint);
        }

        var proposed = ShareSettingsRules.Apply(current, parsed);
        var check = ShareSettingsRules.Run(_rules, current, proposed, new SettingsEnvironment(environment.Current.ObjectStorageConfigured));
        if (proposed.Get(ShareSettings.EmailPolicy) == EmailPolicy.Required && current.Get(ShareSettings.EmailPolicy) != EmailPolicy.Required
            && !check.Errors.Items.Any(e => e.Field == ShareSettings.EmailPolicy.Key)
            && !await db.Set<MemberEntity>().AnyAsync(m => m.Id == actor.MemberId && m.Email != null && m.EmailVerifiedAt != null, cancellationToken))
        {
            // Otherwise the Administrator would be limited to the verification step by their own change.
            check.Errors.Add(ShareSettings.EmailPolicy.Key, "own_email_unverified",
                "Verify your own email address before requiring verified addresses from every member.");
        }
        check.Errors.ThrowIfAny();

        var applied = await store.ApplyAsync(parsed, actor.MemberId, cancellationToken);
        if (applied.Count > 0)
        {
            var changedKeys = applied.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var handler in changeHandlers)
            {
                await handler.OnChangedAsync(current, proposed, changedKeys, cancellationToken);
            }
        }
        var auditActor = AuditActor.From(actor);
        if (testedFingerprint is not null)
        {
            audit.Administration(AuditActions.EmailTestDelivery, auditActor, "setting", "email.smtp");
        }
        foreach (var change in applied)
        {
            if (change.Key == ShareSettings.SmtpTestedFingerprint.Key)
            {
                // Internal bookkeeping; the test delivery has its own entry.
                continue;
            }
            var secret = secrets.ContainsKey(change.Key);
            audit.Administration(AuditActions.SettingChanged, auditActor, "setting", change.Key,
                [secret ? new AuditChange(change.Key, null, null, Redacted: true) : new AuditChange(change.Key, change.Before, change.After)]);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var after = await store.GetAsync(cancellationToken);
        return ViewOf(after, [.. applied.Select(c => c.Key)]);
    }

    /// <summary>Puts the secrets into the parsed changes. Re-sending a stored secret keeps its ciphertext.</summary>
    private void WithSecrets(
        ShareSettingsSnapshot current, Dictionary<string, JsonNode?> parsed, Dictionary<string, string?> secrets,
        Dictionary<string, string?> protectedSecrets)
    {
        foreach (var (key, secret) in secrets)
        {
            var stored = current.GetJson(ShareSettings.Find(key)!)?.GetValue<string>();
            if (secret is not null && stored is not null && email.Unprotect(stored) == secret)
            {
                // Re-sending the same secret keeps the stored ciphertext, so a tested configuration stays tested.
                parsed.Remove(key);
                continue;
            }
            parsed[key] = protectedSecrets[key] is { } ciphertext ? JsonValue.Create(ciphertext) : null;
        }
    }

    /// <summary>
    /// While members must verify their email address, new SMTP settings must deliver before they are saved, the same
    /// check as switching to required (vision: "the same checks for later policy changes"). Sends a test message with the
    /// proposed settings to the Administrator's own address and returns the fingerprint that delivered, or null when no
    /// test is needed. A failed delivery is audited and refused. Runs before the settings transaction so the failure entry
    /// is kept and no lock is held while the SMTP server answers.
    /// </summary>
    private async Task<string?> TestChangedDeliveryAsync(
        Actor actor, Dictionary<string, JsonNode?> parsed, Dictionary<string, string?> secrets,
        Dictionary<string, string?> protectedSecrets, CancellationToken cancellationToken)
    {
        var current = await store.GetAsync(cancellationToken);
        var changes = new Dictionary<string, JsonNode?>(parsed, StringComparer.Ordinal);
        WithSecrets(current, changes, secrets, protectedSecrets);
        var proposed = ShareSettingsRules.Apply(current, changes);
        if (current.Get(ShareSettings.EmailPolicy) != EmailPolicy.Required || proposed.Get(ShareSettings.EmailPolicy) != EmailPolicy.Required
            || !ShareSettings.EmailDeliveryConfigured(proposed) || ShareSettings.EmailDeliveryTested(proposed)
            || ShareSettings.SmtpFingerprint(proposed) == ShareSettings.SmtpFingerprint(current))
        {
            return null;
        }
        if (email.ServerFrom(proposed) is not { } server)
        {
            return null;
        }
        var to = await db.Set<MemberEntity>().Where(m => m.Id == actor.MemberId && m.EmailVerifiedAt != null).Select(m => m.Email)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw MetashareException.Validation([new FieldError(ShareSettings.SmtpHost.Key, "own_email_unverified",
                "Verify your own email address first. New SMTP settings send a test message to it before they are saved.")]);
        try
        {
            await email.SendAsync(server, TestMessage(to), cancellationToken);
        }
        catch (EmailDeliveryException ex)
        {
            audit.Administration(AuditActions.EmailTestDelivery, AuditActor.From(actor), "setting", "email.smtp", outcome: AuditOutcomes.Failure);
            await db.SaveChangesAsync(cancellationToken);
            throw new MetashareException(ErrorKind.Validation, "email_delivery_failed",
                $"The new SMTP settings were not saved: the test message to your address could not be delivered. {ex.Message}",
                [new FieldError(ShareSettings.SmtpHost.Key, "email_delivery_failed",
                    $"The test message with these settings could not be delivered. {ex.Message}")]);
        }
        return ShareSettings.SmtpFingerprint(proposed);
    }

    /// <summary>
    /// Sends a test message with the stored SMTP settings, by default to the Administrator's own address. A successful
    /// delivery records the settings' fingerprint, which "required and verified" email needs.
    /// </summary>
    public async Task<TestEmailResult> SendTestAsync(Actor actor, string? recipient, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var errors = new FieldErrors();
        var to = Core.Accounts.AccountRules.ValidateEmail(recipient, "recipient", errors);
        errors.ThrowIfAny();
        if (to is null)
        {
            to = await db.Set<MemberEntity>().Where(m => m.Id == actor.MemberId).Select(m => m.Email).SingleOrDefaultAsync(cancellationToken)
                ?? throw MetashareException.Validation([new FieldError("recipient", "required", "Enter an address for the test message.")]);
        }

        var snapshot = await store.GetAsync(cancellationToken);
        var server = email.ServerFrom(snapshot) ?? throw new MetashareException(ErrorKind.Conflict, "email_not_configured",
            "Turn on email delivery and save the SMTP settings before sending a test message.");
        var fingerprint = ShareSettings.SmtpFingerprint(snapshot);
        var auditActor = AuditActor.From(actor);
        try
        {
            await email.SendAsync(server, TestMessage(to), cancellationToken);
        }
        catch (EmailDeliveryException ex)
        {
            audit.Administration(AuditActions.EmailTestDelivery, auditActor, "setting", "email.smtp", outcome: AuditOutcomes.Failure);
            await db.SaveChangesAsync(cancellationToken);
            throw new MetashareException(ErrorKind.Validation, "email_delivery_failed", ex.Message,
                [new FieldError("recipient", "email_delivery_failed", ex.Message)]);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await store.LockAllAsync(cancellationToken);
        // Record the test only if the settings it used are still the stored ones.
        if (ShareSettings.SmtpFingerprint(await store.GetAsync(cancellationToken)) == fingerprint)
        {
            await store.ApplyAsync(new ShareSettingsChanges().Set(ShareSettings.SmtpTestedFingerprint, fingerprint), actor.MemberId, cancellationToken);
        }
        audit.Administration(AuditActions.EmailTestDelivery, auditActor, "setting", "email.smtp");
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new TestEmailResult(true, to);
    }

    public static EmailMessage TestMessage(string to) => new(
        to,
        "Metashare test message",
        "This message confirms that your share can deliver email. No action is needed.");

    private SettingsView ViewOf(ShareSettingsSnapshot snapshot, IReadOnlyList<string>? changed)
    {
        var check = ShareSettingsRules.Run(_rules, snapshot, snapshot, new SettingsEnvironment(environment.Current.ObjectStorageConfigured));
        var groupViews = _groups.Select(g => new SettingsGroupView(g.Id, g.Title, [.. g.Settings.Select(s => g.IsSecret(s.Key)
            ? new SettingView(s.Key, s.Description, null, null, true, snapshot.GetJson(s) is not null)
            : new SettingView(s.Key, s.Description, snapshot.GetJson(s), s.DefaultJson, false, null))])).ToList();
        return new SettingsView(
            groupViews,
            check.Warnings,
            new EmailStatusView(ShareSettings.EmailDeliveryConfigured(snapshot), ShareSettings.EmailDeliveryTested(snapshot)),
            changed);
    }

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
    }
}
