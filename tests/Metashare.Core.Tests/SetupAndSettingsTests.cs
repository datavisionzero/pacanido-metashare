using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Profiles;
using Metashare.Core.Settings;
using Metashare.Core.Setup;

namespace Metashare.Core.Tests;

public sealed class SetupValidatorTests
{
    private static readonly SetupEnvironment NoExtras = new(ObjectStorageConfigured: false);

    private static SetupRequest Valid(JsonObject? settings = null) => new()
    {
        SetupCode = "ignored-here",
        ShareName = "  Night Archive ",
        Administrator = new SetupAdministrator { Username = "founder", Password = "a long and unusual passphrase" },
        Settings = settings,
    };

    private static ShareSettingsSnapshot Apply(ValidatedSetup setup) => new(setup.Settings.Values);

    [Fact]
    public void Applies_the_documented_defaults()
    {
        var setup = SetupValidator.Validate(Valid(), NoExtras);
        Assert.Equal("Night Archive", setup.ShareName);
        Assert.Equal("founder", setup.Username);
        Assert.Null(setup.Email);

        var settings = Apply(setup);
        Assert.Equal("Night Archive", settings.Get(ShareSettings.ShareName));
        Assert.Equal(RegistrationMode.Invitation, settings.Get(ShareSettings.Registration));
        Assert.Equal(EmailPolicy.Optional, settings.Get(ShareSettings.EmailPolicy));
        Assert.False(settings.Get(ShareSettings.ArtworkEnabled));
        Assert.Equal(StandardProfile.Id, settings.Get(ShareSettings.ActiveProfileId));
        Assert.Equal(Role.Reader, settings.Get(ShareSettings.DefaultRole));
        Assert.Equal(7, settings.Get(ShareSettings.InvitationValidityDays));
        Assert.Equal(ShareSettings.All.Count, setup.Settings.Values.Count);
    }

    [Fact]
    public void Reports_every_missing_field_at_once()
    {
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(new SetupRequest(), NoExtras));
        Assert.Equal("validation_failed", ex.Code);
        Assert.Equal(
            ["administrator.password", "administrator.username", "shareName"],
            ex.Fields.Select(f => f.Field).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Rejects_a_share_name_longer_than_100_characters()
    {
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(Valid() with { ShareName = new string('n', 101) }, NoExtras));
        Assert.Equal("shareName", Assert.Single(ex.Fields).Field);
    }

    [Fact]
    public void Accepts_explicit_default_settings()
    {
        var setup = SetupValidator.Validate(Valid(new JsonObject
        {
            ["registration"] = "invitation",
            ["emailPolicy"] = "disabled",
            ["artworkEnabled"] = false,
        }), NoExtras);
        Assert.Equal(EmailPolicy.Disabled, Apply(setup).Get(ShareSettings.EmailPolicy));
    }

    [Theory]
    [InlineData("registration", "closed", "invalid_value")]
    [InlineData("emailPolicy", "required", "smtp_required")]
    [InlineData("emailPolicy", "sometimes", "invalid_value")]
    [InlineData("colour", "blue", "unknown_setting")]
    public void Rejects_unavailable_settings(string name, string value, string code)
    {
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(Valid(new JsonObject { [name] = value }), NoExtras));
        var error = Assert.Single(ex.Fields);
        Assert.Equal($"settings.{name}", error.Field);
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void Artwork_requires_object_storage()
    {
        var request = Valid(new JsonObject { ["artworkEnabled"] = true });
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(request, NoExtras));
        Assert.Equal("object_storage_required", Assert.Single(ex.Fields).Code);
        var setup = SetupValidator.Validate(request, NoExtras with { ObjectStorageConfigured = true });
        Assert.True(Apply(setup).Get(ShareSettings.ArtworkEnabled));
    }

    [Fact]
    public void Moderation_rules_and_daily_api_limits_can_be_chosen_during_setup()
    {
        var setup = SetupValidator.Validate(Valid(new JsonObject
        {
            ["minimumConfirmations"] = 2,
            ["directPublication"] = false,
            ["automaticApprovalEnabled"] = true,
            ["automaticApprovalHours"] = 72,
            ["automaticApprovalWithPotentialDuplicates"] = true,
            ["correctionReminderHours"] = 12,
            ["correctionCloseHours"] = 96,
            ["dailyApiLimits"] = new JsonObject { ["reader"] = 1000, ["trusted_contributor"] = 50000, ["moderator"] = 0 },
        }), NoExtras);
        var settings = Apply(setup);
        Assert.Equal(2, settings.Get(ShareSettings.MinimumConfirmations));
        Assert.False(settings.Get(ShareSettings.DirectPublicationForTrustedRoles));
        Assert.True(settings.Get(ShareSettings.AutomaticApprovalEnabled));
        Assert.Equal(72, settings.Get(ShareSettings.AutomaticApprovalHours));
        Assert.True(settings.Get(ShareSettings.AutomaticApprovalWithDuplicates));
        Assert.Equal(12, settings.Get(ShareSettings.CorrectionReminderHours));
        Assert.Equal(96, settings.Get(ShareSettings.CorrectionCloseHours));
        Assert.Equal(1000, settings.Get(ShareSettings.DailyApiLimit(Role.Reader)));
        Assert.Equal(50000, settings.Get(ShareSettings.DailyApiLimit(Role.TrustedContributor)));
        Assert.Equal(0, settings.Get(ShareSettings.DailyApiLimit(Role.Moderator)));
        // Roles left out keep the default.
        Assert.Equal(ShareSettings.DefaultDailyApiRequests, settings.Get(ShareSettings.DailyApiLimit(Role.Contributor)));
        Assert.Equal(ShareSettings.DefaultDailyApiRequests, settings.Get(ShareSettings.DailyApiLimit(Role.Administrator)));
    }

    [Fact]
    public void Setup_without_settings_keeps_the_documented_moderation_and_limit_defaults()
    {
        var settings = Apply(SetupValidator.Validate(Valid(), NoExtras));
        Assert.True(settings.Get(ShareSettings.DirectPublicationForTrustedRoles));
        Assert.False(settings.Get(ShareSettings.AutomaticApprovalEnabled));
        Assert.Equal(24, settings.Get(ShareSettings.AutomaticApprovalHours));
        Assert.False(settings.Get(ShareSettings.AutomaticApprovalWithDuplicates));
        Assert.Equal(24, settings.Get(ShareSettings.CorrectionReminderHours));
        Assert.Equal(48, settings.Get(ShareSettings.CorrectionCloseHours));
        Assert.All(ShareSettings.DailyApiLimits, limit => Assert.Equal(10_000, settings.Get(limit)));
    }

    [Theory]
    [InlineData("""{"directPublication":"yes"}""", "settings.directPublication", "invalid_value")]
    [InlineData("""{"automaticApprovalHours":0}""", "settings.automaticApprovalHours", "out_of_range")]
    [InlineData("""{"automaticApprovalHours":1.5}""", "settings.automaticApprovalHours", "invalid_value")]
    [InlineData("""{"correctionCloseHours":"48"}""", "settings.correctionCloseHours", "invalid_value")]
    [InlineData("""{"dailyApiLimits":5}""", "settings.dailyApiLimits", "invalid_value")]
    [InlineData("""{"dailyApiLimits":{"guest":5}}""", "settings.dailyApiLimits.guest", "unknown_setting")]
    [InlineData("""{"dailyApiLimits":{"reader":-1}}""", "settings.dailyApiLimits.reader", "out_of_range")]
    [InlineData("""{"dailyApiLimits":{"moderator":10000001}}""", "settings.dailyApiLimits.moderator", "out_of_range")]
    public void Rejects_invalid_moderation_rules_and_limits_with_the_field_name(string settings, string field, string code)
    {
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(Valid(JsonNode.Parse(settings)!.AsObject()), NoExtras));
        var error = Assert.Single(ex.Fields);
        Assert.Equal(field, error.Field);
        Assert.Equal(code, error.Code);
    }

    [Theory]
    [InlineData("review.corrections.reminder_hours", "settings.correctionReminderHours")]
    [InlineData("api.daily_limit.trusted_contributor", "settings.dailyApiLimits.trusted_contributor")]
    [InlineData("email.smtp.sender", "settings.smtp.senderAddress")]
    [InlineData("registration.email_policy", "settings.emailPolicy")]
    [InlineData("profiles.pictures_enabled", "settings.profiles.pictures_enabled")]
    public void Rule_errors_point_at_the_setup_field(string key, string field)
    {
        Assert.Equal(field, SetupValidator.FieldFor(key));
    }

    [Fact]
    public void Email_must_be_empty_when_email_is_disabled()
    {
        var request = Valid(new JsonObject { ["emailPolicy"] = "disabled" });
        request = request with { Administrator = request.Administrator! with { Email = "founder@example.com" } };
        var ex = Assert.Throws<MetashareException>(() => SetupValidator.Validate(request, NoExtras));
        Assert.Equal("administrator.email", Assert.Single(ex.Fields).Field);
    }
}

public sealed class ShareSettingsTests
{
    [Fact]
    public void Missing_values_report_defaults()
    {
        var snapshot = ShareSettingsSnapshot.Defaults;
        Assert.Null(snapshot.Get(ShareSettings.ShareName));
        Assert.Equal(RegistrationMode.Invitation, snapshot.Get(ShareSettings.Registration));
    }

    [Fact]
    public void Enums_are_stored_as_snake_case_strings()
    {
        Assert.Equal("\"trusted_contributor\"", ShareSettings.DefaultRole.ToJson(Role.TrustedContributor)!.ToJsonString());
        Assert.Equal(EmailPolicy.Disabled, ShareSettings.EmailPolicy.FromJson(JsonValue.Create("disabled")));
    }

    [Fact]
    public void Unreadable_stored_values_fall_back_to_the_default()
    {
        Assert.Equal(7, ShareSettings.InvitationValidityDays.FromJson(JsonValue.Create("seven")));
    }

    [Fact]
    public void Changes_are_validated()
    {
        var changes = new ShareSettingsChanges();
        Assert.Throws<ArgumentException>(() => changes.Set(ShareSettings.InvitationValidityDays, 0));
        Assert.Throws<ArgumentException>(() => changes.Set(ShareSettings.DefaultRole, Role.Administrator));
        changes.Set(ShareSettings.InvitationValidityDays, 30);
        Assert.Equal(30, new ShareSettingsSnapshot(changes.Values).Get(ShareSettings.InvitationValidityDays));
    }

    [Fact]
    public void Setting_keys_are_unique_and_snake_case()
    {
        var keys = ShareSettings.All.Select(s => s.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, k => Assert.Matches("^[a-z]+(_[a-z]+)*(\\.[a-z]+(_[a-z]+)*)+$", k));
    }
}
