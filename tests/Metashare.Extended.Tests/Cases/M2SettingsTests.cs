using System.Net;
using System.Text.Json.Nodes;
using Metashare.Core.Settings;
using Metashare.Extended.Tests.Infrastructure;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// The M2 settings groups of both features through the Administrators' settings endpoint: every changeable setting
/// belongs to a group, the review, limit, and account security values are validated with their rules, and every change
/// is audited with its before and after values.
/// </summary>
public sealed class M2SettingsTests(PostgresFixture postgres)
{
    /// <summary>
    /// Settings with their own endpoints or managed by the share: the active profile (profile editor), the catalog
    /// requirements (validated against the profile), and the SMTP test fingerprint.
    /// </summary>
    private static readonly string[] Internal = [ShareSettings.ActiveProfileId.Key, ShareSettings.CatalogRequirements.Key, ShareSettings.SmtpTestedFingerprint.Key];

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Case", "M2-17")]
    public async Task Every_setting_an_Administrator_controls_belongs_to_exactly_one_group()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();
        var settings = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        var keys = settings.Groups.SelectMany(g => g.Settings).Select(s => s.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ShareSettings.All.Select(s => s.Key).Except(Internal).Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
        Assert.Equal(["contributions.max_open_submissions"], settings.Groups.Single(g => g.Id == "contributions").Settings.Select(s => s.Key));
        Assert.Equal(20, settings.Value("contributions.max_open_submissions")!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "M2-12")]
    [Trait("Case", "M2-14")]
    [Trait("Case", "M2-17")]
    public async Task Review_and_limit_settings_are_validated_and_audited_with_before_and_after()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        async Task<FieldErrorDto> Refused(JsonObject values) =>
            Assert.Single((await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values }, HttpStatusCode.UnprocessableEntity)).Fields!);

        Assert.Equal("review.automatic_approval.hours", (await Refused(new JsonObject { ["review.automatic_approval.hours"] = 0 })).Field);
        Assert.Equal("review.automatic_approval.hours", (await Refused(new JsonObject { ["review.automatic_approval.hours"] = 8761 })).Field);
        Assert.Equal("review.corrections.close_hours", (await Refused(new JsonObject { ["review.corrections.close_hours"] = 0 })).Field);
        var order = await Refused(new JsonObject { ["review.corrections.reminder_hours"] = 6, ["review.corrections.close_hours"] = 6 });
        Assert.Equal(("review.corrections.reminder_hours", "reminder_after_closure"), (order.Field, order.Code));
        Assert.Equal("contributions.max_open_submissions", (await Refused(new JsonObject { ["contributions.max_open_submissions"] = 0 })).Field);
        Assert.Empty((await admin.AuditAsync("setting.changed")).Items);

        var changed = await admin.UpdateSettingsAsync(new JsonObject
        {
            ["review.automatic_approval.enabled"] = true,
            ["review.automatic_approval.hours"] = 12,
            ["review.automatic_approval.allow_potential_duplicates"] = true,
            ["review.corrections.reminder_hours"] = 2,
            ["review.corrections.close_hours"] = 6,
            ["contributions.max_open_submissions"] = 1,
        });
        Assert.Equal(6, changed.Changed!.Count);
        var audit = (await admin.AuditAsync("setting.changed")).Items.ToDictionary(e => e.Subject!.Id!, e => e.Changes![0]!);
        Assert.Equal(6, audit.Count);
        void Expect(string key, JsonNode before, JsonNode after)
        {
            Assert.True(JsonNode.DeepEquals(before, audit[key]["before"]), key);
            Assert.True(JsonNode.DeepEquals(after, audit[key]["after"]), key);
        }
        Expect("review.automatic_approval.enabled", false, true);
        Expect("review.automatic_approval.hours", 24, 12);
        Expect("review.automatic_approval.allow_potential_duplicates", false, true);
        Expect("review.corrections.reminder_hours", 24, 2);
        Expect("review.corrections.close_hours", 48, 6);
        Expect("contributions.max_open_submissions", 20, 1);
    }

    [Fact]
    [Trait("Case", "M2-02")]
    [Trait("Case", "M2-07")]
    public async Task Account_security_settings_are_validated_and_audited_with_before_and_after()
    {
        await using var share = await TestShare.StartAsync(postgres);
        var admin = await share.CompleteSetupAsync();

        async Task<FieldErrorDto> Refused(JsonObject values) =>
            Assert.Single((await admin.FailAsync(HttpMethod.Patch, "/api/web/admin/settings", new { values }, HttpStatusCode.UnprocessableEntity)).Fields!);

        Assert.Equal("security.two_factor_policy", (await Refused(new JsonObject { ["security.two_factor_policy"] = "everyone" })).Field);
        Assert.Equal("accounts.deletion_grace_days", (await Refused(new JsonObject { ["accounts.deletion_grace_days"] = -1 })).Field);
        Assert.Equal("accounts.deletion_grace_days", (await Refused(new JsonObject { ["accounts.deletion_grace_days"] = 366 })).Field);

        var settings = await admin.GetAsync<SettingsDto>("/api/web/admin/settings");
        Assert.Equal(("optional", 14), (settings.Value("security.two_factor_policy")!.GetValue<string>(), settings.Value("accounts.deletion_grace_days")!.GetValue<int>()));
        await admin.UpdateSettingsAsync(new JsonObject { ["accounts.deletion_grace_days"] = 0, ["security.two_factor_policy"] = "privileged_accounts" });
        // The new policy covers the Administrator, who enrolls before reading the audit log.
        Assert.Equal("two_factor_enrollment_required", (await admin.FailAsync(HttpMethod.Get, "/api/web/admin/audit", null, HttpStatusCode.Forbidden)).Code);
        await admin.EnrollTwoFactorAsync(share);
        var audit = (await admin.AuditAsync("setting.changed")).Items.ToDictionary(e => e.Subject!.Id!, e => e.Changes![0]!);
        Assert.Equal((14, 0), (audit["accounts.deletion_grace_days"]["before"]!.GetValue<int>(), audit["accounts.deletion_grace_days"]["after"]!.GetValue<int>()));
        Assert.Equal(("optional", "privileged_accounts"),
            (audit["security.two_factor_policy"]["before"]!.GetValue<string>(), audit["security.two_factor_policy"]["after"]!.GetValue<string>()));
    }
}
