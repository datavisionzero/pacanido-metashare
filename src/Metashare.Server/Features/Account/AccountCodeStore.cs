using System.Security.Cryptography;
using Metashare.Core.Accounts;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Account;

/// <summary>What a single-use account code is for.</summary>
public static class AccountCodeKinds
{
    /// <summary>A personal password recovery code from account settings.</summary>
    public const string Recovery = "recovery";

    /// <summary>A 2FA backup code that completes a sign-in after the password. It never resets a password.</summary>
    public const string Backup = "backup";

    /// <summary>A temporary recovery code an Administrator issued after verifying the member's identity.</summary>
    public const string Assisted = "assisted";

    /// <summary>A password reset token sent to the member's verified email address.</summary>
    public const string EmailReset = "email_reset";
}

public sealed class AccountCodeEntity
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public string Kind { get; set; } = "";

    public byte[] CodeHash { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public Guid? IssuedBy { get; set; }
}

internal sealed class AccountCodeEntityConfiguration : IEntityTypeConfiguration<AccountCodeEntity>
{
    public void Configure(EntityTypeBuilder<AccountCodeEntity> builder)
    {
        builder.ToTable("account_codes");
        builder.HasKey(c => c.Id);
    }
}

/// <summary>
/// Stores and redeems single-use account codes as SHA-256 verifiers. Redemption is one conditional update, so two
/// concurrent requests with the same code cannot both succeed. Expiry is checked from stored timestamps.
/// </summary>
public sealed class AccountCodeStore(MetashareDbContext db, TimeProvider clock)
{
    /// <summary>Replaces every unused code of a kind with a new set and returns the codes in clear text, once.</summary>
    public async Task<IReadOnlyList<string>> ReplaceSetAsync(Guid memberId, string kind, CancellationToken cancellationToken)
    {
        await InvalidateAsync(memberId, [kind], cancellationToken);
        var now = clock.GetUtcNow();
        var codes = AccountCodes.NewSet();
        foreach (var code in codes)
        {
            db.Add(new AccountCodeEntity
            {
                Id = Guid.CreateVersion7(now),
                MemberId = memberId,
                Kind = kind,
                CodeHash = AccountCodes.Hash(code),
                CreatedAt = now,
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        return codes;
    }

    /// <summary>Issues one expiring code of a kind, replacing earlier unused ones of that kind.</summary>
    public async Task<string> IssueAsync(Guid memberId, string kind, TimeSpan lifetime, Guid? issuedBy, CancellationToken cancellationToken)
    {
        await InvalidateAsync(memberId, [kind], cancellationToken);
        var now = clock.GetUtcNow();
        var code = AccountCodes.New();
        db.Add(new AccountCodeEntity
        {
            Id = Guid.CreateVersion7(now),
            MemberId = memberId,
            Kind = kind,
            CodeHash = AccountCodes.Hash(code),
            CreatedAt = now,
            ExpiresAt = now + lifetime,
            IssuedBy = issuedBy,
        });
        await db.SaveChangesAsync(cancellationToken);
        return code;
    }

    /// <summary>Issues an expiring high-entropy token of a kind, such as an email reset link.</summary>
    public async Task<string> IssueTokenAsync(Guid memberId, string kind, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        await InvalidateAsync(memberId, [kind], cancellationToken);
        var now = clock.GetUtcNow();
        var token = Secrets.NewToken(32);
        db.Add(new AccountCodeEntity
        {
            Id = Guid.CreateVersion7(now),
            MemberId = memberId,
            Kind = kind,
            CodeHash = Secrets.Hash(token),
            CreatedAt = now,
            ExpiresAt = now + lifetime,
        });
        await db.SaveChangesAsync(cancellationToken);
        return token;
    }

    /// <summary>
    /// Marks a member's unused, unexpired code of one of the kinds as used and returns its kind, or null when no such
    /// code exists. A concurrent second redemption finds the code used and gets null.
    /// </summary>
    public async Task<string?> RedeemAsync(Guid memberId, string? input, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
    {
        if (AccountCodes.Normalize(input) is not { } canonical)
        {
            return null;
        }
        return await RedeemHashAsync(memberId, AccountCodes.Hash(canonical), kinds, cancellationToken);
    }

    /// <summary>Redeems a token of a kind without knowing the member. Returns the member, or null.</summary>
    public async Task<Guid?> RedeemTokenAsync(string? token, string kind, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }
        var hash = Secrets.Hash(token.Trim());
        var now = clock.GetUtcNow();
        var rows = await db.QueryAsync(
            """
            UPDATE account_codes SET used_at = @now
            WHERE kind = @kind AND code_hash = @hash AND used_at IS NULL AND expires_at > @now
            RETURNING member_id
            """,
            r => r.GetGuid(0), cancellationToken,
            RawSql.Param("now", now), RawSql.Param("kind", kind), RawSql.Param("hash", hash));
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>Unused codes of a kind that still work.</summary>
    public Task<int> CountUsableAsync(Guid memberId, string kind, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return db.Set<AccountCodeEntity>()
            .CountAsync(c => c.MemberId == memberId && c.Kind == kind && c.UsedAt == null && (c.ExpiresAt == null || c.ExpiresAt > now), cancellationToken);
    }

    /// <summary>Deletes every unused code of the given kinds, for example when a new set replaces them.</summary>
    public Task<int> InvalidateAsync(Guid memberId, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken) =>
        db.Set<AccountCodeEntity>()
            .Where(c => c.MemberId == memberId && kinds.Contains(c.Kind) && c.UsedAt == null)
            .ExecuteDeleteAsync(cancellationToken);

    private async Task<string?> RedeemHashAsync(Guid memberId, byte[] hash, IReadOnlyCollection<string> kinds, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var rows = await db.QueryAsync(
            """
            UPDATE account_codes SET used_at = @now
            WHERE member_id = @member AND kind = ANY(@kinds) AND code_hash = @hash AND used_at IS NULL
              AND (expires_at IS NULL OR expires_at > @now)
            RETURNING kind
            """,
            r => r.GetString(0), cancellationToken,
            RawSql.Param("now", now), RawSql.Param("member", memberId), RawSql.Param("kinds", kinds.ToArray()), RawSql.Param("hash", hash));
        return rows.Count == 1 ? rows[0] : null;
    }
}

/// <summary>Encrypts authenticator secrets with the Data Protection key ring, which is part of every backup.</summary>
public sealed class TwoFactorSecrets(IDataProtectionProvider dataProtection)
{
    private IDataProtector Protector => dataProtection.CreateProtector("Metashare.TotpSecret.v1");

    public string Protect(byte[] secret) => Protector.Protect(Convert.ToBase64String(secret));

    /// <summary>Decrypts a stored secret, or returns null when the key ring cannot read it.</summary>
    public byte[]? Unprotect(string? protectedSecret)
    {
        if (protectedSecret is null)
        {
            return null;
        }
        try
        {
            return Convert.FromBase64String(Protector.Unprotect(protectedSecret));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
