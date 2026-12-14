using Metashare.Core.ApiKeys;
using Metashare.Core.Invitations;
using Metashare.Core.Security;

namespace Metashare.Core.Tests;

public sealed class ApiKeyTokenTests
{
    [Fact]
    public void Generated_keys_have_the_documented_format_and_round_trip()
    {
        var token = ApiKeyToken.Generate();
        var text = token.ToString();
        Assert.StartsWith("mshr_", text, StringComparison.Ordinal);
        Assert.Matches("^mshr_[a-z0-9]{16}_[A-Za-z0-9_-]{43}$", text);
        Assert.True(ApiKeyToken.TryParse(text, out var parsed));
        Assert.Equal(token, parsed);
    }

    [Fact]
    public void Secrets_containing_underscores_still_parse()
    {
        var text = "mshr_abcdefghij012345_" + "_A-b_" + new string('x', 40);
        Assert.True(ApiKeyToken.TryParse(text, out var parsed));
        Assert.Equal("abcdefghij012345", parsed.KeyId);
        Assert.StartsWith("_A-b_", parsed.Secret, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer mshr_abc")]
    [InlineData("mshr_short_secretsecretsecretsecretsecretsecret")]
    [InlineData("mshr_ABCDEFGHIJ012345_secretsecretsecretsecretsecretsecret")]
    [InlineData("mshr_abcdefghij012345_tooshort")]
    [InlineData("mshr_abcdefghij012345_secret with spaces secret secret secret")]
    [InlineData("xxxx_abcdefghij012345_secretsecretsecretsecretsecretsecret")]
    public void Malformed_keys_are_rejected(string? value) => Assert.False(ApiKeyToken.TryParse(value, out _));

    [Fact]
    public void Two_generated_keys_differ()
    {
        Assert.NotEqual(ApiKeyToken.Generate().ToString(), ApiKeyToken.Generate().ToString());
    }
}

public sealed class SecretsTests
{
    [Fact]
    public void Verifiers_match_only_the_original_token()
    {
        var token = Secrets.NewToken();
        var hash = Secrets.Hash(token);
        Assert.Equal(32, hash.Length);
        Assert.True(Secrets.Matches(token, hash));
        Assert.False(Secrets.Matches(token + "x", hash));
        Assert.False(Secrets.Matches(token, null));
    }

    [Fact]
    public void Tokens_carry_256_bits_and_are_url_safe()
    {
        var token = Secrets.NewToken();
        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
    }

    [Fact]
    public void Grouped_codes_use_an_unambiguous_alphabet()
    {
        var code = Secrets.NewGroupedCode();
        Assert.Matches("^[A-HJ-NP-Z2-9]{5}(-[A-HJ-NP-Z2-9]{5}){3}$", code);
    }
}

public sealed class InvitationRulesTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Pending_until_expiry()
    {
        Assert.Equal(InvitationStatus.Pending, InvitationRules.StatusAt(Now.AddSeconds(1), null, null, Now));
        Assert.Equal(InvitationStatus.Expired, InvitationRules.StatusAt(Now, null, null, Now));
    }

    [Fact]
    public void Redemption_and_revocation_take_precedence_over_expiry()
    {
        Assert.Equal(InvitationStatus.Redeemed, InvitationRules.StatusAt(Now.AddDays(-1), Now.AddDays(-2), null, Now));
        Assert.Equal(InvitationStatus.Revoked, InvitationRules.StatusAt(Now.AddDays(-1), null, Now.AddDays(-2), Now));
    }

    [Theory]
    [InlineData(InvitationStatus.Pending, "pending")]
    [InlineData(InvitationStatus.Redeemed, "redeemed")]
    [InlineData(InvitationStatus.Expired, "expired")]
    [InlineData(InvitationStatus.Revoked, "revoked")]
    public void Status_wire_names(InvitationStatus status, string wire) => Assert.Equal(wire, status.ToWire());
}
