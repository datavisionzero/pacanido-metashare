using Metashare.Core.Accounts;
using Metashare.Core.Errors;

namespace Metashare.Core.Tests;

public sealed class AccountRulesTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData("Night_Owl-42")]
    [InlineData("a.b")]
    [InlineData("12345678901234567890123456789012")]
    public void Accepts_valid_usernames(string username)
    {
        var errors = new FieldErrors();
        Assert.Equal(username, AccountRules.ValidateUsername(username, "username", errors));
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("", "required")]
    [InlineData("   ", "required")]
    [InlineData("ab", "length")]
    [InlineData("123456789012345678901234567890123", "length")]
    [InlineData("_hidden", "invalid_characters")]
    [InlineData("has space", "invalid_characters")]
    [InlineData("émile", "invalid_characters")]
    [InlineData("a@b", "invalid_characters")]
    public void Rejects_invalid_usernames(string username, string code)
    {
        var errors = new FieldErrors();
        Assert.Null(AccountRules.ValidateUsername(username, "username", errors));
        Assert.Equal(code, Assert.Single(errors.Items).Code);
    }

    [Fact]
    public void Usernames_are_trimmed_and_compared_without_case()
    {
        var errors = new FieldErrors();
        Assert.Equal("Alice", AccountRules.ValidateUsername("  Alice ", "u", errors));
        Assert.Equal(AccountRules.NormalizeUsername("ALICE"), AccountRules.NormalizeUsername("alice"));
    }

    [Fact]
    public void Display_name_is_optional_and_limited_to_64_characters()
    {
        var errors = new FieldErrors();
        Assert.Null(AccountRules.ValidateDisplayName("  ", "displayName", errors));
        Assert.Equal("Ada Lovelace", AccountRules.ValidateDisplayName(" Ada Lovelace ", "displayName", errors));
        Assert.Equal(new string('é', 64), AccountRules.ValidateDisplayName(new string('é', 64), "displayName", errors));
        Assert.False(errors.Any);
        Assert.Null(AccountRules.ValidateDisplayName(new string('x', 65), "displayName", errors));
        Assert.Equal("length", Assert.Single(errors.Items).Code);
    }

    [Theory]
    [InlineData("member@example.com", true)]
    [InlineData("first.last+tag@sub.example.org", true)]
    [InlineData("no-at-sign", false)]
    [InlineData("two@@example.com", false)]
    [InlineData("user@localhost", false)]
    [InlineData("spaced user@example.com", false)]
    public void Validates_email_addresses(string email, bool valid)
    {
        var errors = new FieldErrors();
        var result = AccountRules.ValidateEmail(email, "email", errors);
        Assert.Equal(valid, result is not null);
        Assert.Equal(!valid, errors.Any);
    }

    [Fact]
    public void Blank_email_is_allowed()
    {
        var errors = new FieldErrors();
        Assert.Null(AccountRules.ValidateEmail("", "email", errors));
        Assert.Null(AccountRules.ValidateEmail(null, "email", errors));
        Assert.False(errors.Any);
    }
}

public sealed class PasswordPolicyTests
{
    [Theory]
    [InlineData("correct horse battery staple")]
    [InlineData("Tr0ub4dor&3-but-longer")]
    [InlineData("ünïcødé-passphrase")]
    public void Accepts_long_unusual_passwords(string password)
    {
        var errors = new FieldErrors();
        PasswordPolicy.Validate(password, "member", "password", errors);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("", "required")]
    [InlineData("short", "too_short")]
    [InlineData("123456789", "too_short")]
    [InlineData("1234567890", "common_password")]
    [InlineData("qwertyuiop", "common_password")]
    [InlineData("QWERTYUIOP", "common_password")]
    [InlineData("aaaaaaaaaaaa", "common_password")]
    public void Rejects_weak_passwords(string password, string code)
    {
        var errors = new FieldErrors();
        PasswordPolicy.Validate(password, "member", "password", errors);
        Assert.Equal(code, Assert.Single(errors.Items).Code);
    }

    [Fact]
    public void Rejects_password_equal_to_username()
    {
        var errors = new FieldErrors();
        PasswordPolicy.Validate("LongUsername1", "longusername1", "password", errors);
        Assert.Equal("matches_username", Assert.Single(errors.Items).Code);
    }

    [Fact]
    public void Rejects_passwords_longer_than_the_maximum()
    {
        var errors = new FieldErrors();
        PasswordPolicy.Validate(new string('x', 200) + new string('y', 57), null, "password", errors);
        Assert.Equal("too_long", Assert.Single(errors.Items).Code);
    }

    [Theory]
    [InlineData("e\u0301", 1)]
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466", 1)]
    [InlineData("caf\u00E9 \U0001F3AC", 6)]
    [InlineData("e\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301\u0301", 1)]
    public void Characters_are_counted_as_members_see_them(string text, int expected)
    {
        Assert.Equal(expected, AccountRules.CountCharacters(text));
    }

    [Fact]
    public void Text_that_stacks_more_code_points_than_a_character_may_hold_counts_by_code_points()
    {
        // 41 code points in one text element count as three characters, so no validated text can exceed the database
        // backstop of 16 code points per character.
        Assert.Equal(3, AccountRules.CountCharacters("e" + new string('\u0301', 40)));
        var limit = 100;
        var accepted = string.Concat(Enumerable.Repeat("e" + new string('\u0301', 40), 39));
        Assert.True(AccountRules.CountCharacters(accepted) <= limit);
        Assert.True(accepted.EnumerateRunes().Count() <= limit * AccountRules.MaxCodePointsPerCharacter);
    }

    [Fact]
    public void Embedded_blocklist_is_loaded()
    {
        Assert.True(PasswordPolicy.BlocklistCount > 5000);
    }
}
