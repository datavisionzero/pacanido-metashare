using System.Security.Cryptography;
using Metashare.Core.Accounts;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Profiles;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Core.Setup;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Email;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Setup;

public sealed class SetupStateEntity
{
    public short Id { get; set; } = 1;

    public byte[]? CodeHash { get; set; }

    public string? CodeProtected { get; set; }

    public string? CodeSource { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public Guid? CompletedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Set by <c>backup restore</c>: until an Administrator reopens the share, only Administrators have access.</summary>
    public DateTimeOffset? RestoreReviewSince { get; set; }

    public DateTimeOffset? LastRestoredAt { get; set; }

    public DateTimeOffset? RestoredBackupCreatedAt { get; set; }

    /// <summary>How many active API keys the most recent restore kept: 0 when it revoked them, null without a restore.</summary>
    public long? RestoredApiKeysKept { get; set; }
}

internal sealed class SetupStateEntityConfiguration : IEntityTypeConfiguration<SetupStateEntity>
{
    public void Configure(EntityTypeBuilder<SetupStateEntity> builder)
    {
        builder.ToTable("setup_state");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
    }
}

public enum SetupStatus
{
    Pending,
    Complete,
}

public static class SetupCodeSource
{
    public const string Configured = "configured";
    public const string Generated = "generated";
}

/// <summary>The outcome of a completed setup, with recommendations that did not change any setting.</summary>
public sealed record SetupCompleted(Guid AdministratorId, string AdministratorUsername, string ShareName, IReadOnlyList<SettingWarning> Warnings);

/// <summary>What <c>setup code</c> may reveal.</summary>
public sealed record SetupCodeInfo(SetupStatus Status, string? Source, string? GeneratedCode);

/// <summary>
/// What the installation offers, which limits the settings setup and administration may choose: whether the object
/// storage connection is configured and verified.
/// </summary>
public sealed class SetupEnvironmentProvider(ObjectStorageVerification storage)
{
    public SetupEnvironment Current => new(ObjectStorageConfigured: storage.IsVerified);
}

/// <summary>
/// Initial setup, shared by the web wizard and <c>setup init</c>. Completing setup creates the first Administrator,
/// stores the share settings, activates the Standard profile, and permanently invalidates the setup code in one
/// transaction. A conditional update on the single setup row makes a competing second attempt fail.
/// </summary>
public sealed class SetupService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberPasswords passwords,
    ShareSettingsStore settings,
    SetupEnvironmentProvider environment,
    IDataProtectionProvider dataProtection,
    EmailDelivery email,
    IEnumerable<IShareSettingsRule> rules,
    AuditLog audit,
    ObjectStorageService storage,
    ILogger<SetupService> logger)
{
    private IDataProtector Protector => dataProtection.CreateProtector("Metashare.SetupCode.v1");

    public async Task<SetupStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var completed = await db.Set<SetupStateEntity>().AsNoTracking()
            .Where(s => s.Id == 1).Select(s => s.CompletedAt).FirstOrDefaultAsync(cancellationToken);
        return completed is null ? SetupStatus.Pending : SetupStatus.Complete;
    }

    public Task<SetupCompleted> CompleteAsync(SetupRequest request, CancellationToken cancellationToken) =>
        CompleteAsync(request, AuditSources.Web, cancellationToken);

    /// <param name="request">The wizard or <c>setup init</c> input.</param>
    /// <param name="source">The entry point for the audit log: <c>web</c> or <c>cli</c>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<SetupCompleted> CompleteAsync(SetupRequest request, string source, CancellationToken cancellationToken)
    {
        var state = await db.Set<SetupStateEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, cancellationToken);
        if (state?.CompletedAt is not null)
        {
            throw SetupComplete();
        }
        var code = request.SetupCode?.Trim();
        if (string.IsNullOrEmpty(code) || state?.CodeHash is null || !Secrets.Matches(code, state.CodeHash))
        {
            throw InvalidCode();
        }

        // Guided and unattended setup enable artwork when a verified connection exists, so test a configured one now.
        await storage.EnsureVerifiedForSetupAsync(cancellationToken);
        var setup = SetupValidator.Validate(request, environment.Current);
        var warnings = await CheckSettingsAsync(setup, cancellationToken);
        var passwordHash = passwords.Hash(setup.Password);
        var now = clock.GetUtcNow();
        var adminId = Guid.CreateVersion7(now);
        var codeHash = state.CodeHash;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The single conditional update both checks and consumes the code. A competing attempt waits for this row
        // lock, then sees completed_at set and updates nothing.
        var claimed = await db.Set<SetupStateEntity>()
            .Where(s => s.Id == 1 && s.CompletedAt == null && s.CodeHash == codeHash)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.CompletedAt, now)
                .SetProperty(s => s.CompletedBy, adminId)
                .SetProperty(s => s.CodeHash, (byte[]?)null)
                .SetProperty(s => s.CodeProtected, (string?)null)
                .SetProperty(s => s.UpdatedAt, now), cancellationToken);
        if (claimed != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw await GetStatusAsync(cancellationToken) == SetupStatus.Complete ? SetupComplete() : InvalidCode();
        }

        db.Add(new MemberEntity
        {
            Id = adminId,
            Username = setup.Username,
            UsernameNormalized = AccountRules.NormalizeUsername(setup.Username),
            DisplayName = setup.DisplayName,
            Email = setup.Email,
            EmailNormalized = setup.Email is null ? null : AccountRules.NormalizeEmail(setup.Email),
            PasswordHash = passwordHash,
            Role = Role.Administrator,
            Status = MemberStatus.Active,
            CreatedAt = now,
            PasswordChangedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);

        var definition = StandardProfile.Definition().ToJsonString();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO profiles (id, name, description, publisher_revision, definition, source, created_at)
            VALUES ({StandardProfile.Id}, {StandardProfile.Name}, {StandardProfile.Description}, NULL, {definition}::jsonb, 'builtin', {now})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);
        await settings.ApplyAsync(setup.Settings, adminId, cancellationToken);
        audit.Administration(AuditActions.SetupCompleted, new AuditActor(adminId, source), "share", null);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation("Initial setup completed; the first Administrator account was created");
        return new SetupCompleted(adminId, setup.Username, setup.ShareName, warnings);
    }

    /// <summary>
    /// Encrypts the SMTP password, proves delivery with a test message to the Administrator when setup requires
    /// verified addresses, and runs the same cross-setting rules as the administration settings.
    /// </summary>
    private async Task<IReadOnlyList<SettingWarning>> CheckSettingsAsync(ValidatedSetup setup, CancellationToken cancellationToken)
    {
        if (setup.SmtpPassword is { } password)
        {
            setup.Settings.Set(ShareSettings.SmtpPassword, email.Protect(password));
        }
        var proposed = new ShareSettingsSnapshot(setup.Settings.Values);
        if (setup.RequiresDeliveryTest && email.ServerFrom(proposed) is { } server)
        {
            try
            {
                await email.SendAsync(server, AdminSettingsService.TestMessage(setup.Email!), cancellationToken);
            }
            catch (EmailDeliveryException ex)
            {
                throw MetashareException.Validation([new FieldError("settings.smtp", "email_delivery_failed",
                    $"The test message to the Administrator's address could not be delivered: {ex.Message}")]);
            }
            setup.Settings.Set(ShareSettings.SmtpTestedFingerprint, ShareSettings.SmtpFingerprint(proposed));
            proposed = new ShareSettingsSnapshot(setup.Settings.Values);
        }
        var check = ShareSettingsRules.Run(rules, ShareSettingsSnapshot.Defaults, proposed, new SettingsEnvironment(environment.Current.ObjectStorageConfigured));
        if (check.Errors.Any)
        {
            throw MetashareException.Validation([.. check.Errors.Items.Select(e => e with { Field = SetupValidator.FieldFor(e.Field) })]);
        }
        return check.Warnings;
    }

    /// <summary>Returns the generated setup code while setup is pending. A configured code is never revealed.</summary>
    public async Task<SetupCodeInfo> RevealCodeAsync(CancellationToken cancellationToken)
    {
        var state = await db.Set<SetupStateEntity>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, cancellationToken);
        if (state?.CompletedAt is not null)
        {
            return new SetupCodeInfo(SetupStatus.Complete, null, null);
        }
        if (state is { CodeSource: SetupCodeSource.Generated, CodeProtected: { } protectedCode })
        {
            try
            {
                return new SetupCodeInfo(SetupStatus.Pending, SetupCodeSource.Generated, Protector.Unprotect(protectedCode));
            }
            catch (CryptographicException)
            {
                logger.LogWarning("The stored setup code cannot be decrypted; restart the server to generate a new one");
            }
        }
        return new SetupCodeInfo(SetupStatus.Pending, state?.CodeSource, null);
    }

    /// <summary>
    /// Prepares the setup code at startup while setup is pending: stores the verifier of a configured code, or
    /// generates one code and keeps it until setup completes. A completed setup is never reopened.
    /// </summary>
    public async Task EnsureCodeAsync(string? configuredCode, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO setup_state (id, updated_at) VALUES (1, {now}) ON CONFLICT (id) DO NOTHING", cancellationToken);
        var state = await db.Set<SetupStateEntity>().AsNoTracking().SingleAsync(s => s.Id == 1, cancellationToken);
        if (state.CompletedAt is not null)
        {
            logger.LogInformation("Setup is complete");
            return;
        }

        if (configuredCode is not null)
        {
            var hash = Secrets.Hash(configuredCode);
            if (state.CodeSource != SetupCodeSource.Configured || state.CodeHash is null || !CryptographicOperations.FixedTimeEquals(state.CodeHash, hash))
            {
                await UpdatePendingCodeAsync(hash, null, SetupCodeSource.Configured, now, cancellationToken);
            }
            logger.LogInformation("Setup is pending. Complete it with the setup code from the deployment configuration");
            return;
        }

        if (state.CodeSource != SetupCodeSource.Generated || state.CodeHash is null || state.CodeProtected is null)
        {
            var code = Secrets.NewGroupedCode();
            await UpdatePendingCodeAsync(Secrets.Hash(code), Protector.Protect(code), SetupCodeSource.Generated, now, cancellationToken);
        }
        logger.LogInformation("Setup is pending. Retrieve the one-time setup code with the command: metashare setup code");
    }

    private Task<int> UpdatePendingCodeAsync(byte[] hash, string? protectedCode, string source, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Set<SetupStateEntity>()
            .Where(s => s.Id == 1 && s.CompletedAt == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.CodeHash, hash)
                .SetProperty(s => s.CodeProtected, protectedCode)
                .SetProperty(s => s.CodeSource, source)
                .SetProperty(s => s.UpdatedAt, now), cancellationToken);

    private static MetashareException SetupComplete() =>
        new(ErrorKind.Conflict, "setup_complete", "This share is already set up. Sign in instead.");

    private static MetashareException InvalidCode() =>
        new(ErrorKind.Forbidden, "invalid_setup_code", "The setup code is not valid.");
}
