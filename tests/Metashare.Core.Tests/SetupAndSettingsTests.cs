using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Profiles;
using Metashare.Core.Settings;
using Metashare.Core.Setup;

namespace Metashare.Core.Tests;

public sealed class SetupValidatorTests
{
    private static readonly SetupEnvironment NoExtras = new(SmtpConfigured: false, ObjectStorageConfigured: false);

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
    [InlineData("registration", "open", "not_supported")]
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
