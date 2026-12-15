using System.Text.Json.Nodes;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Settings;

namespace Metashare.Server.Features.Profiles;

/// <summary>One requirable field with whether the share requires it now.</summary>
public sealed record RequirementOptionView(string Field, string Kind, string? Label, bool Required, bool Available, string? Unavailable);

public sealed record RequirementTypeView(string RecordType, IReadOnlyList<RequirementOptionView> Fields);

/// <summary>The share requirements per record type and the fields that could be required under the active profile.</summary>
public sealed record CatalogRequirementsView(JsonObject Requirements, IReadOnlyList<RequirementTypeView> Types);

public sealed record CatalogRequirementsRequest(JsonObject? Requirements);

/// <summary>An open proposal the new requirements would send to manual review: its submission and the record it fails for.</summary>
public sealed record AffectedProposal(Guid SubmissionId, string Title);

/// <summary>How many open proposals the change sends to manual review, with up to <see cref="ProfileDependencies.SampleSize"/> of them.</summary>
public sealed record AffectedProposals(int Count, IReadOnlyList<AffectedProposal> Items);

/// <summary>
/// What a requirements change would affect: published records that do not meet the new requirements stay editable,
/// but edits cannot clear a required field they already have; open proposals that newly fail a requirement (a new
/// record without it, or an edit that clears it) are flagged for manual review when the change is saved (decision
/// record 0015, proposed decision 3).
/// </summary>
public sealed record RequirementsPreviewView(
    JsonObject Current,
    JsonObject Next,
    IReadOnlyList<FieldError> Errors,
    IReadOnlyDictionary<string, DependentSet> IncompletePublished,
    AffectedProposals OpenProposals);

/// <summary>
/// The administrator minimum requirements per record type (vision: share requirements). They belong to the share,
/// never to the profile file, and none is enabled at first. A requirement must name an optional field the active
/// profile offers; impossible requirements such as a category parent are refused. Changing them applies to new
/// proposals and revalidates open ones; published records keep their data.
/// </summary>
public sealed class CatalogRequirementsService(
    MetashareDbContext db,
    ProfileStore profiles,
    ProfileDependencies dependencies,
    ShareSettingsStore settings,
    OpenSubmissionRecheck recheck,
    AuditLog audit,
    ContentReports.ContributionRedaction redaction)
{
    public async Task<CatalogRequirementsView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var rules = await profiles.GetRulesAsync(cancellationToken);
        return ViewOf(rules);
    }

    public async Task<RequirementsPreviewView> PreviewAsync(Actor actor, CatalogRequirementsRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var rules = await profiles.GetRulesAsync(cancellationToken);
        var (parsed, errors) = CatalogRequirements.Parse(request.Requirements, rules.Profile.Definition, rules.ArtworkEnabled);
        var incomplete = new Dictionary<string, DependentSet>(StringComparer.Ordinal);
        if (parsed is not null)
        {
            foreach (var type in RecordTypes.All)
            {
                var added = parsed.For(type).Except(rules.Requirements.For(type), StringComparer.Ordinal).ToList();
                if (added.Count > 0)
                {
                    incomplete[type.ToWire()] = await dependencies.IncompleteAsync(type, added, cancellationToken);
                }
            }
        }
        var affected = parsed is null ? new AffectedProposals(0, []) : await AffectedOpenProposalsAsync(rules.Requirements, parsed, cancellationToken);
        return new RequirementsPreviewView(rules.Requirements.ToJson(), parsed?.ToJson() ?? request.Requirements ?? [], errors, incomplete, affected);
    }

    /// <summary>
    /// The open submissions whose current revision fails a requirement under <paramref name="next"/> that it passes
    /// now, with the same rules the evaluator applies: a new record must meet every requirement, and an edit or a
    /// reactivation must not clear a required value the record has.
    /// </summary>
    private async Task<AffectedProposals> AffectedOpenProposalsAsync(CatalogRequirements current, CatalogRequirements next, CancellationToken cancellationToken)
    {
        if (RecordTypes.All.All(t => next.For(t).Except(current.For(t), StringComparer.Ordinal).Any() is false))
        {
            return new AffectedProposals(0, []);
        }
        var open = await db.QueryAsync("""
            SELECT s.id, v.proposal::text
            FROM submissions s
            JOIN submission_revisions v ON v.submission_id = s.id AND v.revision = s.current_revision
            WHERE s.status = 'pending'
            ORDER BY s.submitted_at, s.id
            """, r => (Id: r.GetGuid(0), Proposal: r.GetString(1)), cancellationToken);
        var proposals = open.Select(o => (o.Id, Items: Proposals.FromJson(o.Proposal))).ToList();
        var existing = proposals.SelectMany(p => p.Items).Where(i => i.Action.LocksRecord()).Select(i => i.Ref).Distinct(StringComparer.Ordinal).ToArray();
        var documents = await db.QueryAsync("SELECT id, document::text FROM records WHERE id = ANY(@ids)",
            r => (Id: r.GetString(0), Document: r.GetString(1)), cancellationToken, RawSql.Param("ids", existing));
        var currentDocuments = documents.ToDictionary(d => d.Id, d => JsonNode.Parse(d.Document)!.AsObject(), StringComparer.Ordinal);

        IEnumerable<(string Ref, string Field)> Failures(CatalogRequirements requirements, ProposalItem item)
        {
            if (item.Action == ProposalAction.Create)
            {
                return requirements.Missing(item.Type, item.Document).Select(m => (item.Ref, m.Field));
            }
            if (item.Action.LocksRecord() && currentDocuments.TryGetValue(item.Ref, out var document))
            {
                // An empty reactivation document stands for the archived document unchanged.
                var proposed = item.Action == ProposalAction.Reactivate && item.Document.Count == 0 ? document : item.Document;
                return requirements.CheckEdit(item.Type, document, proposed).Errors.Select(m => (item.Ref, m.Field));
            }
            return [];
        }

        // A proposal that edits a withheld record is named by the record ID, like in every other list of submissions.
        var redactor = await redaction.ForAsync([], [], cancellationToken);
        var affected = new List<AffectedProposal>();
        foreach (var (id, items) in proposals)
        {
            var failing = items.FirstOrDefault(i => Failures(next, i).Except(Failures(current, i)).Any());
            if (failing is not null)
            {
                affected.Add(new AffectedProposal(id, redactor.Title(failing.Ref, failing.Label)));
            }
        }
        return new AffectedProposals(affected.Count, [.. affected.Take(ProfileDependencies.SampleSize)]);
    }

    public async Task<CatalogRequirementsView> UpdateAsync(Actor actor, CatalogRequirementsRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // The same lock as every settings change and profile publication: the profile cannot change underneath.
        await settings.LockAllAsync(cancellationToken);
        var rules = await profiles.GetRulesAsync(cancellationToken);
        var (parsed, errors) = CatalogRequirements.Parse(request.Requirements, rules.Profile.Definition, rules.ArtworkEnabled);
        if (errors.Count > 0 || parsed is null)
        {
            throw MetashareException.Validation([.. errors.Select(e => e with { Field = $"requirements.{e.Field}" })]);
        }
        var applied = await settings.ApplyAsync(new ShareSettingsChanges().Set(ShareSettings.CatalogRequirements, parsed.ToJson()), actor.MemberId, cancellationToken);
        if (applied.Count > 0)
        {
            var auditActor = AuditActor.From(actor);
            foreach (var change in applied)
            {
                audit.Administration(AuditActions.SettingChanged, auditActor, "setting", change.Key, [new AuditChange(change.Key, change.Before, change.After)]);
            }
            await db.SaveChangesAsync(cancellationToken);
            await recheck.RecheckAllOpenAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(rules with { Requirements = parsed });
    }

    public static CatalogRequirementsView ViewOf(CatalogRules rules)
    {
        var definition = rules.Profile.Definition;
        var types = RecordTypes.All.Select(type => new RequirementTypeView(type.ToWire(),
        [
            .. RecordFields.For(type).Where(f => !f.Required).Select(f =>
            {
                var problem = CatalogRequirements.CheckRequirable(type, f.Name, definition, rules.ArtworkEnabled);
                return new RequirementOptionView(f.Name, f.Kind.ToString().ToLowerInvariant(), definition.Label(type, f.Name),
                    rules.Requirements.For(type).Contains(f.Name), problem is null, problem?.Message);
            }),
        ])).ToList();
        return new CatalogRequirementsView(rules.Requirements.ToJson(), types);
    }

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
    }
}

/// <summary>
/// The share requirements that make artwork mandatory, such as a required video cover. While any is active, catalog
/// artwork cannot be turned off (vision: turning off artwork; decision record 0017).
/// </summary>
public sealed class CatalogArtworkRequirements(ProfileStore profiles) : Images.IArtworkRequirementSource
{
    public async Task<IReadOnlyList<Images.ArtworkRequirement>> ActiveAsync(CancellationToken cancellationToken)
    {
        var rules = await profiles.GetRulesAsync(cancellationToken);
        return [.. rules.Requirements.ArtworkRequirements().Select(r => new Images.ArtworkRequirement(
            $"requirements.{r.Type.ToWire()}.{r.Field.Name}", $"the share requirement {r.Field.Name} for new {r.Type.ToCollection()}"))];
    }
}
