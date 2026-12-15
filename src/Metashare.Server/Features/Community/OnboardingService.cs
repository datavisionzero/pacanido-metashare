using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Settings;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Community;

/// <summary>The checklist steps (vision "Optional onboarding checklist"). Keys are stable.</summary>
public static class OnboardingSteps
{
    public const string Profile = "profile";
    public const string Security = "security";
    public const string Rules = "rules";
    public const string ApiKey = "api_key";
    public const string Contribution = "contribution";

    /// <summary>Steps the member marks as done themselves; the rest are derived from the account.</summary>
    public static readonly IReadOnlySet<string> Manual = new HashSet<string>(StringComparer.Ordinal) { Rules };
}

public sealed record OnboardingStepView(string Key, bool Done, bool Manual);

/// <summary>The member's checklist: only steps that apply to the current role and the share's settings.</summary>
public sealed record OnboardingView(bool Dismissed, IReadOnlyList<OnboardingStepView> Steps);

public sealed record OnboardingStepRequest(bool Done);

/// <summary>
/// The optional onboarding checklist on the community dashboard. Progress is saved per member; dismissing it is
/// permanent. Dismissing or skipping it never waives mandatory two-factor authentication or document acknowledgments,
/// which are enforced elsewhere regardless of the checklist.
/// </summary>
public sealed class OnboardingService(MetashareDbContext db, ShareSettingsStore settings, TimeProvider clock)
{
    public async Task<OnboardingView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var member = await db.Set<MemberEntity>().AsNoTracking().SingleAsync(m => m.Id == actor.MemberId, cancellationToken);
        var progress = await db.Set<OnboardingProgressEntity>().AsNoTracking().SingleOrDefaultAsync(p => p.MemberId == actor.MemberId, cancellationToken);
        var marked = progress?.StepsDone ?? [];
        var snapshot = await settings.GetAsync(cancellationToken);
        var facts = (await db.QueryAsync("""
            SELECT
                EXISTS (SELECT 1 FROM image_references WHERE holder_kind = 'profile' AND member_id = @id),
                EXISTS (SELECT 1 FROM account_codes WHERE member_id = @id AND kind = 'recovery'),
                EXISTS (SELECT 1 FROM api_keys WHERE member_id = @id),
                EXISTS (SELECT 1 FROM submissions WHERE author_id = @id) OR EXISTS (SELECT 1 FROM record_revisions WHERE author_id = @id),
                ARRAY(SELECT kind FROM community_documents WHERE published_revision IS NOT NULL AND kind IN ('community_rules', 'contribution_guidelines')),
                ARRAY(SELECT d.kind FROM community_documents d JOIN document_acknowledgments a
                      ON a.kind = d.kind AND a.revision = d.published_revision AND a.member_id = @id
                      WHERE d.kind IN ('community_rules', 'contribution_guidelines'))
            """, r => new
        {
            Picture = r.GetBoolean(0),
            RecoveryCodes = r.GetBoolean(1),
            ApiKey = r.GetBoolean(2),
            Contributed = r.GetBoolean(3),
            Documents = r.GetFieldValue<string[]>(4),
            Acknowledged = r.GetFieldValue<string[]>(5),
        }, cancellationToken, RawSql.Param("id", actor.MemberId)))[0];

        var contributor = RolePermissions.Has(member.Role, Permission.ContributeChanges);
        var steps = new List<OnboardingStepView>();
        if (snapshot.Get(ShareSettings.CommunityProfilesEnabled))
        {
            steps.Add(new(OnboardingSteps.Profile, !string.IsNullOrEmpty(member.DisplayName) || !string.IsNullOrEmpty(member.Bio) || facts.Picture, false));
        }
        steps.Add(new(OnboardingSteps.Security, facts.RecoveryCodes && member.TwoFactorEnabled, false));
        // The rules step lists what is published for the role: the community rules, and the guidelines for contributors.
        var documents = facts.Documents.Where(d => d == "community_rules" || contributor).ToArray();
        if (documents.Length > 0)
        {
            steps.Add(new(OnboardingSteps.Rules, marked.Contains(OnboardingSteps.Rules) || documents.All(facts.Acknowledged.Contains), true));
        }
        if (snapshot.Get(ShareSettings.DailyApiLimit(member.Role)) > 0)
        {
            steps.Add(new(OnboardingSteps.ApiKey, facts.ApiKey, false));
        }
        if (contributor)
        {
            steps.Add(new(OnboardingSteps.Contribution, facts.Contributed, false));
        }
        return new OnboardingView(progress?.DismissedAt is not null, steps);
    }

    public async Task<OnboardingView> MarkAsync(Actor actor, string step, OnboardingStepRequest request, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        if (!OnboardingSteps.Manual.Contains(step))
        {
            throw MetashareException.NotFound("step_not_found", "This step completes on its own once you finish it.");
        }
        var now = clock.GetUtcNow();
        var steps = request.Done ? new[] { step } : [];
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO onboarding_progress (member_id, steps_done, updated_at) VALUES ({actor.MemberId}, {steps}, {now})
            ON CONFLICT (member_id) DO UPDATE SET
                steps_done = CASE WHEN {request.Done}
                    THEN (SELECT ARRAY(SELECT DISTINCT unnest(onboarding_progress.steps_done || {steps})))
                    ELSE array_remove(onboarding_progress.steps_done, {step}) END,
                updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        return await GetAsync(actor, cancellationToken);
    }

    public async Task<OnboardingView> DismissAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.RequireWeb();
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO onboarding_progress (member_id, dismissed_at, updated_at) VALUES ({actor.MemberId}, {now}, {now})
            ON CONFLICT (member_id) DO UPDATE SET dismissed_at = COALESCE(onboarding_progress.dismissed_at, EXCLUDED.dismissed_at), updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        return await GetAsync(actor, cancellationToken);
    }
}
