using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Settings;

namespace Metashare.Core.Tests;

/// <summary>The review policy as a pure function (case M2-12): mandatory human review always wins.</summary>
public sealed class ReviewPolicyTests
{
    private static ReviewPolicyInput New(Role role, bool direct = true, bool auto = false, int hours = 24) =>
        new(ReviewSubject.NewProposal, role, direct, auto, hours, ActionKinds: [ReviewActionKinds.CatalogEdit]);

    private static ReviewPolicyInput Queued(Role role, bool direct = true, bool auto = true, int hours = 24) =>
        new(ReviewSubject.QueuedWork, role, direct, auto, hours, ActionKinds: [ReviewActionKinds.CatalogEdit]);

    private static void AssertRoute(ReviewPolicyInput input, ReviewRouteKind kind, string reason)
    {
        var route = ReviewPolicy.Decide(input);
        Assert.Equal((kind, reason), (route.Kind, route.Reason));
    }

    [Theory]
    [Trait("Case", "M2-12")]
    [InlineData(Role.TrustedContributor)]
    [InlineData(Role.Moderator)]
    [InlineData(Role.Administrator)]
    public void Trusted_roles_publish_directly_only_while_the_setting_allows_it(Role role)
    {
        AssertRoute(New(role), ReviewRouteKind.PublishDirectly, ReviewReasons.DirectPublication);
        // Disabled: every catalog edit needs a different Moderator or Administrator, and no timer replaces that review.
        AssertRoute(New(role, direct: false, auto: true), ReviewRouteKind.ManualDecision, ReviewReasons.TrustedReviewRequired);
        AssertRoute(Queued(role, direct: false, auto: true), ReviewRouteKind.ManualDecision, ReviewReasons.TrustedReviewRequired);
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void Contributors_wait_for_a_manual_decision_unless_timed_approval_is_on()
    {
        AssertRoute(New(Role.Contributor), ReviewRouteKind.ManualDecision, ReviewReasons.AutomaticApprovalOff);
        var timed = ReviewPolicy.Decide(New(Role.Contributor, auto: true, hours: 6));
        Assert.Equal((ReviewRouteKind.TimedApproval, ReviewReasons.AutomaticApproval, TimeSpan.FromHours(6)), (timed.Kind, timed.Reason, timed.WaitingPeriod));
        Assert.Equal("timed_approval", timed.Wire);
        // A non-positive waiting period never runs a timer.
        AssertRoute(New(Role.Contributor, auto: true, hours: 0), ReviewRouteKind.ManualDecision, ReviewReasons.AutomaticApprovalOff);
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void Potential_duplicates_rule_out_the_timer_unless_explicitly_allowed_and_direct_publication_by_trusted_contributors()
    {
        AssertRoute(New(Role.Contributor, auto: true) with { HasPotentialDuplicates = true }, ReviewRouteKind.ManualDecision, ReviewReasons.PotentialDuplicates);
        AssertRoute(New(Role.Contributor, auto: true) with { HasPotentialDuplicates = true, AllowAutomaticApprovalWithDuplicates = true },
            ReviewRouteKind.TimedApproval, ReviewReasons.AutomaticApproval);
        // Allowing duplicates never turns the timer on by itself.
        AssertRoute(New(Role.Contributor) with { HasPotentialDuplicates = true, AllowAutomaticApprovalWithDuplicates = true },
            ReviewRouteKind.ManualDecision, ReviewReasons.AutomaticApprovalOff);
        // A flagged duplicate, even an explained one, needs a manual decision, which rules out direct publication by a
        // Trusted Contributor (vision on potential duplicates and on manual decisions).
        AssertRoute(New(Role.TrustedContributor) with { HasPotentialDuplicates = true }, ReviewRouteKind.ManualDecision, ReviewReasons.PotentialDuplicates);
        AssertRoute(New(Role.TrustedContributor, auto: true) with { HasPotentialDuplicates = true }, ReviewRouteKind.ManualDecision, ReviewReasons.PotentialDuplicates);
        // The explicit allowance admits the usual timer, never direct publication.
        AssertRoute(New(Role.TrustedContributor, auto: true) with { HasPotentialDuplicates = true, AllowAutomaticApprovalWithDuplicates = true },
            ReviewRouteKind.TimedApproval, ReviewReasons.AutomaticApproval);
        AssertRoute(New(Role.TrustedContributor, direct: false) with { HasPotentialDuplicates = true }, ReviewRouteKind.ManualDecision, ReviewReasons.TrustedReviewRequired);
        // A Moderator or Administrator who carries out the change makes the manual decision themselves.
        foreach (var role in new[] { Role.Moderator, Role.Administrator })
        {
            AssertRoute(New(role) with { HasPotentialDuplicates = true }, ReviewRouteKind.PublishDirectly, ReviewReasons.DirectPublication);
            AssertRoute(New(role, direct: false) with { HasPotentialDuplicates = true }, ReviewRouteKind.ManualDecision, ReviewReasons.TrustedReviewRequired);
        }
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void Manual_intervention_and_requested_corrections_stick_whatever_the_settings()
    {
        var everythingAllowed = Queued(Role.Contributor) with { AllowAutomaticApprovalWithDuplicates = true };
        AssertRoute(everythingAllowed, ReviewRouteKind.TimedApproval, ReviewReasons.AutomaticApproval);
        AssertRoute(everythingAllowed with { ChangesRequested = true }, ReviewRouteKind.ManualDecision, ReviewReasons.ChangesRequested);
        AssertRoute(everythingAllowed with { StickyRequirement = ReviewReasons.ManualReviewRequired }, ReviewRouteKind.ManualDecision, ReviewReasons.ManualReviewRequired);
        AssertRoute(everythingAllowed with { StickyRequirement = ReviewReasons.ConflictFound }, ReviewRouteKind.ManualDecision, ReviewReasons.ConflictFound);
        AssertRoute(everythingAllowed with { StickyRequirement = ReviewReasons.AuthorSuspended }, ReviewRouteKind.ManualDecision, ReviewReasons.AuthorSuspended);
        AssertRoute(everythingAllowed with { StickyRequirement = "something_new" }, ReviewRouteKind.ManualDecision, ReviewReasons.ManualReviewRequired);
        AssertRoute(everythingAllowed with { HasUnresolvedConflicts = true }, ReviewRouteKind.ManualDecision, ReviewReasons.UnresolvedConflicts);
        // Reused work of a rejected, closed, or withdrawn submission needs a fresh manual decision, even from a trusted role.
        AssertRoute(New(Role.Administrator) with { StickyRequirement = ReviewReasons.ResubmittedWork }, ReviewRouteKind.ManualDecision, ReviewReasons.ResubmittedWork);
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void A_restricted_author_never_passes_on_a_timer_and_the_reason_is_transient()
    {
        var route = ReviewPolicy.Decide(Queued(Role.Contributor) with { AuthorRestricted = true });
        Assert.Equal((ReviewRouteKind.ManualDecision, ReviewReasons.AuthorRestricted), (route.Kind, route.Reason));
        Assert.True(ReviewReasons.IsTransient(route.Reason));
        Assert.False(ReviewReasons.IsTransient(ReviewReasons.ChangesRequested));
        // A restricted trusted author cannot publish directly either.
        AssertRoute(New(Role.Moderator) with { AuthorRestricted = true }, ReviewRouteKind.ManualDecision, ReviewReasons.AuthorRestricted);
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void Promotion_never_publishes_queued_work_and_cannot_bypass_a_request_for_changes()
    {
        // The author was promoted while the work waited: queued work keeps its route and never publishes directly.
        AssertRoute(Queued(Role.TrustedContributor, auto: false), ReviewRouteKind.ManualDecision, ReviewReasons.AutomaticApprovalOff);
        AssertRoute(Queued(Role.Administrator, auto: true), ReviewRouteKind.TimedApproval, ReviewReasons.AutomaticApproval);
        AssertRoute(Queued(Role.Administrator) with { ChangesRequested = true }, ReviewRouteKind.ManualDecision, ReviewReasons.ChangesRequested);
    }

    [Theory]
    [Trait("Case", "M2-12")]
    [InlineData(ReviewActionKinds.Archival)]
    [InlineData(ReviewActionKinds.Reactivation)]
    [InlineData(ReviewActionKinds.Reassignment)]
    [InlineData("a_kind_added_later")]
    public void Actions_that_always_need_a_decision_win_over_every_setting(string kind)
    {
        Assert.True(ReviewActionKinds.RequiresManualDecision(kind));
        AssertRoute(New(Role.Administrator, auto: true) with { ActionKinds = [ReviewActionKinds.CatalogEdit, kind] },
            ReviewRouteKind.ManualDecision, ReviewReasons.ActionRequiresDecision);
        Assert.False(ReviewActionKinds.RequiresManualDecision(ReviewActionKinds.CatalogEdit));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void Authors_never_decide_their_own_submission_and_only_reviewers_decide()
    {
        var author = Guid.NewGuid();
        Assert.False(ReviewPolicy.CanDecide(author, Role.Administrator, author));
        Assert.True(ReviewPolicy.CanDecide(Guid.NewGuid(), Role.Administrator, author));
        Assert.True(ReviewPolicy.CanDecide(Guid.NewGuid(), Role.Moderator, author));
        Assert.False(ReviewPolicy.CanDecide(Guid.NewGuid(), Role.TrustedContributor, author));
    }

    [Fact]
    [Trait("Case", "M2-12")]
    public void The_web_preview_needs_a_fresh_confirmation_after_any_edit_and_the_api_preview_is_optional()
    {
        Assert.True(PreviewConfirmation.Required(webEntryPoint: true));
        Assert.False(PreviewConfirmation.Required(webEntryPoint: false));
        Assert.True(PreviewConfirmation.IsCurrent(3, "digest", 3, "digest"));
        Assert.False(PreviewConfirmation.IsCurrent(3, "digest", 4, "digest"));
        Assert.False(PreviewConfirmation.IsCurrent(3, "digest", 3, "changed"));
    }

    [Fact]
    [Trait("Case", "M2-14")]
    public void Correction_deadlines_are_fixed_at_the_request_and_closure_suppresses_the_reminder()
    {
        var requested = new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);
        var deadlines = CorrectionDeadlines.From(requested, 24, 48);
        Assert.Equal((requested.AddHours(24), requested.AddHours(48)), (deadlines.RemindAt, deadlines.CloseAt));
        Assert.Equal(CorrectionStep.None, deadlines.Due(requested.AddHours(23)));
        Assert.Equal(CorrectionStep.Remind, deadlines.Due(requested.AddHours(24)));
        Assert.Equal(CorrectionStep.Close, deadlines.Due(requested.AddHours(72)));
        Assert.Throws<ArgumentOutOfRangeException>(() => CorrectionDeadlines.From(requested, 6, 6));
    }

    [Fact]
    [Trait("Case", "M2-14")]
    public void The_correction_reminder_must_come_before_closure()
    {
        var current = ShareSettingsSnapshot.Defaults;
        Assert.Empty(ShareSettingsRules.Run(ReviewSettingsRules.All, current, current, new SettingsEnvironment(false)).Errors.Items);
        var proposed = ShareSettingsRules.Apply(current, new ShareSettingsChanges()
            .Set(ShareSettings.CorrectionReminderHours, 6).Set(ShareSettings.CorrectionCloseHours, 6).Values);
        var error = Assert.Single(ShareSettingsRules.Run(ReviewSettingsRules.All, current, proposed, new SettingsEnvironment(false)).Errors.Items);
        Assert.Equal((ShareSettings.CorrectionReminderHours.Key, "reminder_after_closure"), (error.Field, error.Code));
        Assert.False(ShareSettings.AutomaticApprovalEnabled.Default);
        Assert.Equal((24, 48), (ShareSettings.CorrectionReminderHours.Default, ShareSettings.CorrectionCloseHours.Default));
        Assert.NotNull(ShareSettings.AutomaticApprovalHours.Validate(0));
    }

    [Fact]
    [Trait("Case", "M2-16")]
    public void Retention_deletes_after_thirty_days_with_a_reminder_seven_days_before()
    {
        var start = new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(start.AddDays(30), Retention.DeleteAt(start));
        Assert.Equal(start.AddDays(23), Retention.RemindAt(start));
        Assert.False(Retention.IsExpired(null, start));
        Assert.False(Retention.IsExpired(start.AddDays(30), start.AddDays(29)));
        Assert.True(Retention.IsExpired(start.AddDays(30), start.AddDays(30)));
    }
}
