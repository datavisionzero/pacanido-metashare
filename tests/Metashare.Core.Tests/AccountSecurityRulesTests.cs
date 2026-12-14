using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Metashare.Core.Accounts;
using Metashare.Core.Members;
using Metashare.Core.Settings;

namespace Metashare.Core.Tests;

public sealed class AccountSecurityRulesTests
{
    private static readonly byte[] Sha1Seed = Encoding.ASCII.GetBytes("12345678901234567890");
    private static readonly byte[] Sha256Seed = Encoding.ASCII.GetBytes("12345678901234567890123456789012");
    private static readonly byte[] Sha512Seed = Encoding.ASCII.GetBytes("1234567890123456789012345678901234567890123456789012345678901234");

    // RFC 6238, appendix B: eight-digit codes for the three HMAC algorithms.
    [Theory]
    [InlineData(59L, "94287082", "46119246", "90693936")]
    [InlineData(1111111109L, "07081804", "68084774", "25091201")]
    [InlineData(1111111111L, "14050471", "67062674", "99943326")]
    [InlineData(1234567890L, "89005924", "91819424", "93441116")]
    [InlineData(2000000000L, "69279037", "90698825", "38618901")]
    [InlineData(20000000000L, "65353130", "77737706", "47863826")]
    public void Totp_matches_the_RFC_6238_test_vectors(long unixSeconds, string sha1, string sha256, string sha512)
    {
        var step = Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds));
        Assert.Equal(sha1, Totp.Compute(Sha1Seed, step, 8, HashAlgorithmName.SHA1));
        Assert.Equal(sha256, Totp.Compute(Sha256Seed, step, 8, HashAlgorithmName.SHA256));
        Assert.Equal(sha512, Totp.Compute(Sha512Seed, step, 8, HashAlgorithmName.SHA512));
        // The six-digit code authenticator apps show is the last six digits of the same value.
        Assert.Equal(sha1[^6..], Totp.Compute(Sha1Seed, step));
    }

    [Fact]
    public void Totp_accepts_one_step_of_drift_and_returns_the_matched_step()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var step = Totp.StepAt(now);
        Assert.Equal(step, Totp.Verify(Sha1Seed, Totp.Compute(Sha1Seed, step), now, null));
        Assert.Equal(step - 1, Totp.Verify(Sha1Seed, Totp.Compute(Sha1Seed, step - 1), now, null));
        Assert.Equal(step + 1, Totp.Verify(Sha1Seed, Totp.Compute(Sha1Seed, step + 1), now, null));
        Assert.Null(Totp.Verify(Sha1Seed, Totp.Compute(Sha1Seed, step - 2), now, null));
        Assert.Null(Totp.Verify(Sha1Seed, Totp.Compute(Sha1Seed, step + 2), now, null));
    }

    [Fact]
    public void Totp_rejects_a_replayed_step_and_anything_that_is_not_six_digits()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var step = Totp.StepAt(now);
        var code = Totp.Compute(Sha1Seed, step);
        Assert.Null(Totp.Verify(Sha1Seed, code, now, lastUsedStep: step));
        Assert.Null(Totp.Verify(Sha1Seed, Totp.Compute(Sha1Seed, step - 1), now, lastUsedStep: step - 1));
        Assert.Equal(step, Totp.Verify(Sha1Seed, code, now, lastUsedStep: step - 1));
        Assert.Equal(step, Totp.Verify(Sha1Seed, $"{code[..3]} {code[3..]}", now, null));
        Assert.Null(Totp.Verify(Sha1Seed, null, now, null));
        Assert.Null(Totp.Verify(Sha1Seed, "12345", now, null));
        Assert.Null(Totp.Verify(Sha1Seed, "12345a", now, null));
        Assert.Null(Totp.Verify(Sha1Seed, "1234567", now, null));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_matches_RFC_4648_without_padding(string text, string encoded)
    {
        Assert.Equal(encoded, Base32.Encode(Encoding.ASCII.GetBytes(text)));
        Assert.Equal(text, Encoding.ASCII.GetString(Base32.Decode(encoded.ToLowerInvariant())));
    }

    [Fact]
    public void The_enrollment_uri_carries_the_secret_issuer_and_parameters()
    {
        var uri = Totp.EnrollmentUri("Night Archive", "rhea", Sha1Seed);
        Assert.Equal($"otpauth://totp/Night%20Archive:rhea?secret={Base32.Encode(Sha1Seed)}&issuer=Night%20Archive&algorithm=SHA1&digits=6&period=30", uri);
        Assert.Equal(20, Totp.NewSecret().Length);
    }

    // Rows: Reader, Contributor, Trusted Contributor, Moderator, Administrator.
    [Theory]
    [InlineData(TwoFactorPolicy.Optional, false, false, false, false, false)]
    [InlineData(TwoFactorPolicy.PrivilegedAccounts, false, false, false, true, true)]
    [InlineData(TwoFactorPolicy.TrustedAccounts, false, false, true, true, true)]
    [InlineData(TwoFactorPolicy.AllAccounts, true, true, true, true, true)]
    public void Each_policy_covers_exactly_its_roles(TwoFactorPolicy policy, bool reader, bool contributor, bool trusted, bool moderator, bool administrator)
    {
        Assert.Equal(reader, TwoFactorRules.RequiredFor(policy, Role.Reader));
        Assert.Equal(contributor, TwoFactorRules.RequiredFor(policy, Role.Contributor));
        Assert.Equal(trusted, TwoFactorRules.RequiredFor(policy, Role.TrustedContributor));
        Assert.Equal(moderator, TwoFactorRules.RequiredFor(policy, Role.Moderator));
        Assert.Equal(administrator, TwoFactorRules.RequiredFor(policy, Role.Administrator));
    }

    [Fact]
    public void Enrollment_is_required_for_covered_roles_and_after_an_emergency_reset_until_a_factor_is_active()
    {
        Assert.True(TwoFactorRules.EnrollmentRequired(TwoFactorPolicy.PrivilegedAccounts, Role.Moderator, enrolled: false, resetRequired: false));
        Assert.False(TwoFactorRules.EnrollmentRequired(TwoFactorPolicy.PrivilegedAccounts, Role.Moderator, enrolled: true, resetRequired: false));
        Assert.False(TwoFactorRules.EnrollmentRequired(TwoFactorPolicy.PrivilegedAccounts, Role.Contributor, enrolled: false, resetRequired: false));
        Assert.True(TwoFactorRules.EnrollmentRequired(TwoFactorPolicy.Optional, Role.Administrator, enrolled: false, resetRequired: true));
        Assert.False(TwoFactorRules.EnrollmentRequired(TwoFactorPolicy.Optional, Role.Administrator, enrolled: true, resetRequired: true));

        Assert.True(TwoFactorRules.MayDisable(TwoFactorPolicy.PrivilegedAccounts, Role.Contributor, resetRequired: false));
        Assert.False(TwoFactorRules.MayDisable(TwoFactorPolicy.PrivilegedAccounts, Role.Moderator, resetRequired: false));
        Assert.False(TwoFactorRules.MayDisable(TwoFactorPolicy.Optional, Role.Administrator, resetRequired: true));
    }

    [Fact]
    public void Account_codes_have_four_groups_of_unambiguous_characters_and_are_unique()
    {
        var set = AccountCodes.NewSet();
        Assert.Equal(AccountCodes.SetSize, set.Count);
        Assert.Equal(set.Count, set.Distinct(StringComparer.Ordinal).Count());
        foreach (var code in set)
        {
            Assert.Matches("^[A-HJKMNP-TV-Z2-9]{4}-[A-HJKMNP-TV-Z2-9]{4}-[A-HJKMNP-TV-Z2-9]{4}-[A-HJKMNP-TV-Z2-9]{4}$", code);
        }
        Assert.DoesNotContain(AccountCodes.Alphabet, c => c is '0' or '1' or 'I' or 'L' or 'O' or 'U');
    }

    [Fact]
    public void Account_code_input_ignores_case_spaces_and_hyphens_and_rejects_anything_else()
    {
        var code = AccountCodes.New();
        Assert.Equal(code, AccountCodes.Normalize(code.ToLowerInvariant()));
        Assert.Equal(code, AccountCodes.Normalize($"  {code.Replace("-", " ", StringComparison.Ordinal)} "));
        Assert.Equal(code, AccountCodes.Normalize(code.Replace("-", "", StringComparison.Ordinal)));
        Assert.Null(AccountCodes.Normalize(null));
        Assert.Null(AccountCodes.Normalize(code[..^1]));
        Assert.Null(AccountCodes.Normalize(code + "A"));
        Assert.Null(AccountCodes.Normalize("OOOO-0000-1111-IIII"));
        Assert.Null(AccountCodes.Normalize("123456"));
        Assert.Equal(AccountCodes.Hash(code), AccountCodes.Hash(AccountCodes.Normalize(code.ToLowerInvariant())!));
        Assert.NotEqual(AccountCodes.Hash(code), AccountCodes.Hash(AccountCodes.New()));
    }

    [Fact]
    public void The_share_keeps_an_active_Administrator()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        Assert.False(MembershipRules.KeepsActiveAdministrator([new(a, true)], a));
        Assert.True(MembershipRules.KeepsActiveAdministrator([new(a, true), new(b, true)], a));
        // A suspended or deleting Administrator does not count.
        Assert.False(MembershipRules.KeepsActiveAdministrator([new(a, true), new(b, false)], a));
        Assert.True(MembershipRules.KeepsActiveAdministrator([new(a, false), new(b, true)], a));
        Assert.True(MembershipRules.KeepsActiveAdministrator([new(a, true), new(b, false), new(c, true)], c));
        Assert.False(MembershipRules.KeepsActiveAdministrator([], a));
    }

    [Fact]
    public void Only_Administrators_assign_roles_and_removing_Administrator_rights_needs_the_check()
    {
        foreach (var role in Enum.GetValues<Role>())
        {
            Assert.True(MembershipRules.MayAssign(Role.Administrator, role));
            Assert.False(MembershipRules.MayAssign(Role.Moderator, role));
            Assert.False(MembershipRules.MayAssign(Role.TrustedContributor, role));
        }
        Assert.False(MembershipRules.MayAssign(Role.Administrator, (Role)42));
        Assert.True(MembershipRules.RemovesAdministrator(Role.Administrator, Role.Moderator));
        Assert.False(MembershipRules.RemovesAdministrator(Role.Moderator, Role.Reader));
        Assert.False(MembershipRules.RemovesAdministrator(Role.Moderator, Role.Administrator));
    }

    [Fact]
    public void Security_settings_have_their_defaults_and_validation()
    {
        Assert.Equal(TwoFactorPolicy.Optional, ShareSettingsSnapshot.Defaults.Get(ShareSettings.TwoFactorPolicy));
        Assert.Equal(14, ShareSettingsSnapshot.Defaults.Get(ShareSettings.DeletionGraceDays));
        Assert.Null(ShareSettings.DeletionGraceDays.Validate(0));
        Assert.NotNull(ShareSettings.DeletionGraceDays.Validate(-1));
        Assert.NotNull(ShareSettings.DeletionGraceDays.Validate(ShareSettings.MaxDeletionGraceDays + 1));
        Assert.Null(ShareSettings.TwoFactorPolicy.ParseSubmitted(JsonValue.Create("privileged_accounts"), out var normalized));
        Assert.Equal("privileged_accounts", normalized!.GetValue<string>());
        Assert.NotNull(ShareSettings.TwoFactorPolicy.ParseSubmitted(JsonValue.Create("privileged"), out _));
        Assert.Contains(ShareSettings.All, s => s.Key == "security.two_factor_policy");
        Assert.Contains(ShareSettings.All, s => s.Key == "accounts.deletion_grace_days");
    }
}
