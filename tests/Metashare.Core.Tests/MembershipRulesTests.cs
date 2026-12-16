using System.Text.Json.Nodes;
using Metashare.Core.Documents;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Core.Setup;

namespace Metashare.Core.Tests;

public sealed class MembershipSetupTests
{
    private static readonly SetupEnvironment NoExtras = new(ObjectStorageConfigured: false);

    private static SetupRequest Valid(JsonObject? settings = null, string? email = null) => new()
    {
        SetupCode = "ignored-here",
        ShareName = "Night Archive",
        Administrator = new SetupAdministrator { Username = "founder", Password = "a long and unusual passphrase", Email = email },
        Settings = settings,
    };

    private static JsonObject Smtp() => new()
    {
        ["host"] = "mail.example.org",
        ["port"] = 2525,
        ["security"] = "none",
        ["username"] = "relay",
        ["password"] = "relay secret",
        ["senderAddress"] = "share@example.org",
    };

    [Fact]
    public void Open_registration_with_a_contributor_default_is_accepted()
    {
        var setup = SetupValidator.Validate(Valid(new JsonObject { ["registration"] = "open", ["defaultRole"] = "contributor" }), NoExtras);
        var settings = new ShareSettingsSnapshot(setup.Settings.Values);
        Assert.Equal(RegistrationMode.Open, settings.Get(ShareSettings.Registration));
        Assert.Equal(Role.Contributor, settings.Get(ShareSettings.DefaultRole));
    }

    [Fact]
    public void The_default_role_cannot_be_privileged()
    {
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(Valid(new JsonObject { ["defaultRole"] = "moderator" }), NoExtras));
        Assert.Equal("settings.defaultRole", Assert.Single(ex.Fields).Field);
    }

    [Fact]
    public void Smtp_settings_are_stored_and_the_password_is_kept_apart()
    {
        var setup = SetupValidator.Validate(Valid(new JsonObject { ["smtp"] = Smtp() }), NoExtras);
        var settings = new ShareSettingsSnapshot(setup.Settings.Values);
        Assert.True(settings.Get(ShareSettings.SmtpEnabled));
        Assert.Equal("mail.example.org", settings.Get(ShareSettings.SmtpHost));
        Assert.Equal(2525, settings.Get(ShareSettings.SmtpPort));
        Assert.Equal(SmtpSecurity.None, settings.Get(ShareSettings.SmtpSecurity));
        Assert.Equal("share@example.org", settings.Get(ShareSettings.SmtpSender));
        Assert.Null(settings.Get(ShareSettings.SmtpPassword));
        Assert.Equal("relay secret", setup.SmtpPassword);
        Assert.False(setup.RequiresDeliveryTest);
    }

    [Fact]
    public void Required_email_needs_smtp_and_the_administrators_address()
    {
        var noSmtp = Assert.Throws<MetashareException>(() => SetupValidator.Validate(Valid(new JsonObject { ["emailPolicy"] = "required" }), NoExtras));
        Assert.Equal("smtp_required", Assert.Single(noSmtp.Fields).Code);

        var noAddress = Assert.Throws<MetashareException>(() =>
            SetupValidator.Validate(Valid(new JsonObject { ["emailPolicy"] = "required", ["smtp"] = Smtp() }), NoExtras));
        Assert.Equal("administrator.email", Assert.Single(noAddress.Fields).Field);

        var setup = SetupValidator.Validate(Valid(new JsonObject { ["emailPolicy"] = "required", ["smtp"] = Smtp() }, "founder@example.org"), NoExtras);
        Assert.True(setup.RequiresDeliveryTest);
    }

    [Fact]
    public void Incomplete_smtp_settings_name_each_missing_field()
    {
        var ex = Assert.Throws<MetashareException>(() =>
            SetupValidator.Validate(Valid(new JsonObject { ["smtp"] = new JsonObject { ["port"] = 70000 } }), NoExtras));
        Assert.Equal(["settings.smtp.host", "settings.smtp.port", "settings.smtp.senderAddress"], ex.Fields.Select(f => f.Field).Order(StringComparer.Ordinal));
    }
}

public sealed class SettingsRuleTests
{
    private static ShareSettingsSnapshot With(params (ShareSetting Setting, JsonNode? Value)[] values) =>
        ShareSettingsRules.Apply(ShareSettingsSnapshot.Defaults, values.ToDictionary(v => v.Setting.Key, v => v.Value));

    private static (ShareSetting, JsonNode?)[] Delivery() =>
    [
        (ShareSettings.SmtpEnabled, true),
        (ShareSettings.SmtpHost, "mail.example.org"),
        (ShareSettings.SmtpSender, "share@example.org"),
    ];

    private static SettingsCheck Run(ShareSettingsSnapshot current, ShareSettingsSnapshot proposed) =>
        ShareSettingsRules.Run(ShareSettingsRules.Membership, current, proposed, new SettingsEnvironment(ObjectStorageConfigured: false));

    [Fact]
    public void Required_email_needs_configured_delivery()
    {
        var check = Run(ShareSettingsSnapshot.Defaults, With((ShareSettings.EmailPolicy, "required")));
        Assert.Equal("smtp_required", Assert.Single(check.Errors.Items).Code);
    }

    [Fact]
    public void Required_email_needs_a_successful_test_of_the_current_settings()
    {
        var untested = With([.. Delivery(), (ShareSettings.EmailPolicy, "required")]);
        Assert.Equal("smtp_test_required", Assert.Single(Run(ShareSettingsSnapshot.Defaults, untested).Errors.Items).Code);

        var configured = With(Delivery());
        var tested = With([.. Delivery(), (ShareSettings.SmtpTestedFingerprint, ShareSettings.SmtpFingerprint(configured)), (ShareSettings.EmailPolicy, "required")]);
        Assert.Empty(Run(ShareSettingsSnapshot.Defaults, tested).Errors.Items);

        // Changing the server after the test invalidates it.
        var changed = ShareSettingsRules.Apply(tested, new Dictionary<string, JsonNode?> { [ShareSettings.SmtpHost.Key] = "other.example.org" });
        Assert.False(ShareSettings.EmailDeliveryTested(changed));
    }

    [Fact]
    public void Delivery_cannot_be_turned_off_while_email_is_required()
    {
        var configured = With(Delivery());
        var current = With([.. Delivery(), (ShareSettings.SmtpTestedFingerprint, ShareSettings.SmtpFingerprint(configured)), (ShareSettings.EmailPolicy, "required")]);
        var off = ShareSettingsRules.Apply(current, new Dictionary<string, JsonNode?> { [ShareSettings.SmtpEnabled.Key] = false });
        var error = Assert.Single(Run(current, off).Errors.Items);
        Assert.Equal((ShareSettings.SmtpEnabled.Key, "email_required"), (error.Field, error.Code));

    }

    [Fact]
    public void The_share_name_limit_counts_characters_as_members_see_them()
    {
        // An "e" with a combining accent is two code points but one character, like every other limit.
        Assert.Null(ShareSettings.ShareName.Validate(string.Concat(Enumerable.Repeat("e\u0301", 100))));
        Assert.Null(ShareSettings.ShareName.Validate(string.Concat(Enumerable.Repeat("\U0001F3AC", 100))));
        Assert.NotNull(ShareSettings.ShareName.Validate(string.Concat(Enumerable.Repeat("\U0001F3AC", 101))));
    }

    [Fact]
    public void An_smtp_change_while_email_is_required_needs_a_successful_test_of_the_new_settings()
    {
        var configured = With(Delivery());
        var current = With([.. Delivery(), (ShareSettings.SmtpTestedFingerprint, ShareSettings.SmtpFingerprint(configured)), (ShareSettings.EmailPolicy, "required")]);

        // The same checks as switching to required: an untested server is refused.
        var moved = ShareSettingsRules.Apply(current, new Dictionary<string, JsonNode?> { [ShareSettings.SmtpHost.Key] = "other.example.org" });
        var error = Assert.Single(Run(current, moved).Errors.Items);
        Assert.Equal((ShareSettings.SmtpHost.Key, "smtp_test_required"), (error.Field, error.Code));

        // A test of the new settings lets the change through.
        var tested = ShareSettingsRules.Apply(moved, new Dictionary<string, JsonNode?>
        {
            [ShareSettings.SmtpTestedFingerprint.Key] = ShareSettings.SmtpFingerprint(moved),
        });
        Assert.Empty(Run(current, tested).Errors.Items);

        // Changes that leave the SMTP settings alone need no test.
        var unrelated = ShareSettingsRules.Apply(current, new Dictionary<string, JsonNode?> { [ShareSettings.InvitationValidityDays.Key] = 14 });
        Assert.Empty(Run(current, unrelated).Errors.Items);
    }

    [Fact]
    public void Enabled_delivery_needs_a_host_and_a_sender()
    {
        var check = Run(ShareSettingsSnapshot.Defaults, With((ShareSettings.SmtpEnabled, true)));
        Assert.Equal([ShareSettings.SmtpHost.Key, ShareSettings.SmtpSender.Key], check.Errors.Items.Select(e => e.Field));
    }

    [Theory]
    [InlineData("open", "reader", 0, true)]
    [InlineData("invitation", "contributor", 0, true)]
    [InlineData("open", "contributor", 1, false)]
    [InlineData("invitation", "reader", 0, false)]
    public void Open_registration_or_a_contributor_default_recommends_a_confirmation(string mode, string role, int confirmations, bool warns)
    {
        var proposed = With((ShareSettings.Registration, mode), (ShareSettings.DefaultRole, role), (ShareSettings.MinimumConfirmations, confirmations));
        var check = Run(ShareSettingsSnapshot.Defaults, proposed);
        Assert.Empty(check.Errors.Items);
        Assert.Equal(warns, check.Warnings.Any(w => w.Code == ShareSettingsRules.ConfirmationWarningCode));
        // The recommendation never changes the setting.
        Assert.Equal(confirmations, proposed.Get(ShareSettings.MinimumConfirmations));
    }

    [Fact]
    public void Submitted_values_are_parsed_strictly()
    {
        Assert.NotNull(ShareSettings.AuditRetentionDays.ParseSubmitted(JsonValue.Create("ninety"), out _));
        Assert.NotNull(ShareSettings.AuditRetentionDays.ParseSubmitted(JsonValue.Create(0), out _));
        Assert.Null(ShareSettings.AuditRetentionDays.ParseSubmitted(JsonValue.Create(30), out var days));
        Assert.Equal(30, days!.GetValue<int>());
        Assert.NotNull(ShareSettings.Registration.ParseSubmitted(JsonValue.Create("closed"), out _));
        Assert.NotNull(ShareSettings.DefaultRole.ParseSubmitted(JsonValue.Create("administrator"), out _));
        Assert.Null(ShareSettings.SmtpHost.ParseSubmitted(JsonValue.Create("  "), out var host));
        Assert.Null(host);
        Assert.NotNull(ShareSettings.LandingCounts.ParseSubmitted(new JsonArray("videos", "videos"), out _));
        Assert.NotNull(ShareSettings.LandingDocuments.ParseSubmitted(new JsonArray("diary"), out _));
        Assert.Null(ShareSettings.LandingDocuments.ParseSubmitted(new JsonArray("community_rules"), out _));
    }
}

public sealed class DocumentRuleTests
{
    private static readonly DateTimeOffset Joined = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static AcknowledgmentRequest Request(DocumentKind kind, int revision, AcknowledgmentRestriction restriction, int day) =>
        new(kind, revision, restriction, Joined.AddDays(day));

    [Fact]
    public void Requests_published_before_joining_do_not_apply()
    {
        var pending = DocumentRules.Pending(Joined, [Request(DocumentKind.CommunityRules, 1, AcknowledgmentRestriction.Full, -1)], new Dictionary<DocumentKind, int>(), new Dictionary<DocumentKind, int>());
        Assert.Empty(pending);
    }

    [Fact]
    public void The_strictest_pending_restriction_wins()
    {
        var requests = new[]
        {
            Request(DocumentKind.CommunityRules, 2, AcknowledgmentRestriction.ReadOnly, 1),
            Request(DocumentKind.PrivacyPolicy, 1, AcknowledgmentRestriction.Full, 2),
        };
        var current = new Dictionary<DocumentKind, int> { [DocumentKind.CommunityRules] = 2, [DocumentKind.PrivacyPolicy] = 1 };
        var pending = DocumentRules.Pending(Joined, requests, new Dictionary<DocumentKind, int>(), current);
        Assert.Equal(AcknowledgmentRestriction.Full, DocumentRules.Strictest(pending));

        var afterPrivacy = DocumentRules.Pending(Joined, requests, new Dictionary<DocumentKind, int> { [DocumentKind.PrivacyPolicy] = 1 }, current);
        Assert.Equal(AcknowledgmentRestriction.ReadOnly, DocumentRules.Strictest(afterPrivacy));
    }

    [Fact]
    public void An_older_acknowledgment_never_satisfies_a_newer_request_but_a_later_one_does()
    {
        var requests = new[] { Request(DocumentKind.CommunityRules, 3, AcknowledgmentRestriction.ReadOnly, 5) };
        var current = new Dictionary<DocumentKind, int> { [DocumentKind.CommunityRules] = 4 };
        var older = DocumentRules.Pending(Joined, requests, new Dictionary<DocumentKind, int> { [DocumentKind.CommunityRules] = 2 }, current);
        var pending = Assert.Single(older);
        Assert.Equal(4, pending.CurrentRevision);

        var later = DocumentRules.Pending(Joined, requests, new Dictionary<DocumentKind, int> { [DocumentKind.CommunityRules] = 4 }, current);
        Assert.Empty(later);
    }

    [Fact]
    public void Bodies_are_limited_to_100000_characters_and_never_truncated()
    {
        var errors = new FieldErrors();
        Assert.Equal(new string('a', 100_000), DocumentRules.ValidateBody(new string('a', 100_000), "body", errors));
        Assert.False(errors.Any);
        DocumentRules.ValidateBody(new string('a', 100_001), "body", errors);
        Assert.Equal("length", Assert.Single(errors.Items).Code);
    }
}
