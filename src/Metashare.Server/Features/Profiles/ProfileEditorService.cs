using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Profiles;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Profiles;

public static class ProfileDraftModes
{
    /// <summary>Edit the active custom profile under its ID.</summary>
    public const string Edit = "edit";

    /// <summary>Start an independent profile with a new, stable ID from the active definition.</summary>
    public const string Customize = "customize";

    /// <summary>Return to the built-in Standard profile.</summary>
    public const string Standard = "standard";
}

/// <summary>The working copy as the editor shows it. <c>errors</c> lists what blocks publication, by field path.</summary>
public sealed record ProfileDraftView(
    int Version,
    string ProfileId,
    string Mode,
    string BaseProfileId,
    long? BasePublisherRevision,
    string Name,
    string? Description,
    JsonObject Definition,
    IReadOnlyList<FieldError> Errors,
    bool ReadOnly,
    DateTimeOffset UpdatedAt,
    Guid? UpdatedBy);

public sealed record StartProfileDraftRequest(string? Mode);

/// <summary>A profile identity in a preview: the ID and the publisher revision it has or would have.</summary>
public sealed record ProfileIdentity(string Id, long? PublisherRevision, bool BuiltIn);

/// <summary>A share requirement that names a field the next profile lacks.</summary>
public sealed record RequirementImpact(string RecordType, string Field, string Code, string Message);

/// <summary>What publishing the draft would affect.</summary>
public sealed record ProfileImpact(DependentSet PublishedRecords, DependentSet ArchivedRecords, DependentSet OpenProposals, IReadOnlyList<RequirementImpact> Requirements);

/// <summary>One field of a contribution form under the previewed profile, so the editor can show the resulting forms.</summary>
public sealed record FormFieldView(
    string Field,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label,
    bool Required,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? System = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProfileCode>? Codes = null);

public sealed record FormView(string RecordType, IReadOnlyList<FormFieldView> Fields, IReadOnlyDictionary<string, string>? CreditRoles = null);

public sealed record ProfileNotice(string Code, string Message);

/// <summary>
/// The change preview: old and new IDs and publisher revisions, the changed definition entries, every blocking
/// problem, the affected records, proposals, and requirements, warnings for connected libraries, and the resulting
/// forms. A token is issued only when nothing blocks publication; it is bound to the draft version and this preview.
/// </summary>
public sealed record ProfilePreviewView(
    string? PreviewToken,
    int DraftVersion,
    ProfileIdentity Current,
    ProfileIdentity Next,
    bool SwitchesProfile,
    bool DefinitionChanged,
    IReadOnlyList<ProfileChange> Changes,
    IReadOnlyList<FieldError> Errors,
    IReadOnlyList<ProfileNotice> Warnings,
    ProfileImpact Impact,
    JsonObject Requirements,
    IReadOnlyList<FormView> Forms);

/// <param name="Version">The draft version the preview showed.</param>
/// <param name="Requirements">Optional replacement of the share requirements, applied together with the profile.</param>
public sealed record ProfilePreviewRequest(int? Version, JsonObject? Requirements);

public sealed record ProfilePublishRequest(int? Version, string? PreviewToken, JsonObject? Requirements);

public sealed record ProfilePublishResult(string Id, long? PublisherRevision, bool DefinitionChanged, bool SwitchedProfile);

/// <summary>The active profile for members, with the share requirements that the editor marks and the download leaves out.</summary>
public sealed record ProfileView(
    string Id,
    string Name,
    string? Description,
    long? PublisherRevision,
    bool BuiltIn,
    JsonObject Definition,
    DateTimeOffset? UpdatedAt,
    JsonObject Requirements,
    IReadOnlyList<FormView> Forms);

/// <summary>One slot or field the editor can configure, with what the profile currently assigns to it.</summary>
public sealed record ProfileSlotView(string Key, string RecordType, string Field, string Kind);

/// <summary>
/// The Administrators' profile editor (vision: profile editor and profile changes). The built-in profile is read-only:
/// Customize starts a working copy with a new, stable ID, Edit keeps the active custom ID, and Standard returns to the
/// built-in profile. There is one working copy with an optimistic version, so a second Administrator cannot silently
/// overwrite newer work or publish an outdated preview. A draft never affects the catalog, forms, downloads, or APIs.
/// Publication rechecks everything under the settings lock and applies the profile and the requirements together;
/// a failure leaves the previous configuration, the catalog, and the draft untouched. There is no import of any kind:
/// the ID and the publisher revision are always assigned here.
/// </summary>
public sealed class ProfileEditorService(
    MetashareDbContext db,
    TimeProvider clock,
    ProfileStore profiles,
    ProfileDependencies dependencies,
    ShareSettingsStore settings,
    MemberWriteGuard guard,
    OpenSubmissionRecheck recheck,
    AuditLog audit,
    IDataProtectionProvider dataProtection)
{
    public const string CustomIdPrefix = "metashare.";

    private static readonly JsonSerializerOptions DigestOptions = new(JsonSerializerDefaults.Web);

    private IDataProtector TokenProtector => dataProtection.CreateProtector("Metashare.ProfilePreviewToken.v1");

    /// <summary>The active profile with the share requirements and the forms it produces. Every member with catalog access can read it.</summary>
    public async Task<ProfileView> GetActiveAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var rules = await profiles.GetRulesAsync(cancellationToken);
        var profile = rules.Profile;
        return new ProfileView(profile.Id, profile.Name, profile.Description, profile.PublisherRevision, profile.IsStandard,
            (JsonObject)profile.ToFile()["definition"]!.DeepClone(), profile.UpdatedAt, rules.Requirements.ToJson(), Forms(profile.Definition, rules.Requirements));
    }

    /// <summary>The pacanido profile file generated from the published definition, without share requirements.</summary>
    public async Task<(string FileName, byte[] Content)> ExportAsync(Actor actor, CancellationToken cancellationToken)
    {
        actor.Require(Permission.BrowseCatalog);
        var profile = await profiles.GetActiveAsync(cancellationToken);
        var json = profile.ToFile().ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var suffix = profile.PublisherRevision is { } revision ? $"-r{revision}" : "";
        return ($"{profile.Id}{suffix}.json", Encoding.UTF8.GetBytes(json + "\n"));
    }

    /// <summary>Every slot and field the editor offers per record type.</summary>
    public static IReadOnlyList<ProfileSlotView> Slots() =>
    [
        .. RecordTypes.All.SelectMany(t => RecordFields.For(t).Where(f => f.Sidecar || f.ProfileDependent)
            .Select(f => new ProfileSlotView(ProfileDefinition.Key(t, f.Name), t.ToWire(), f.Name, KindOf(f, f.ProfileDependent ? "slot" : "standard")))),
        .. CreditRoles.All.Select(r => new ProfileSlotView($"credits.{r}", "video", r, "credit_role")),
    ];

    public async Task<ProfileDraftView?> GetDraftAsync(Actor actor, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var draft = await db.Set<ProfileDraftEntity>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return draft is null ? null : ViewOf(draft);
    }

    /// <summary>Starts the working copy from the active profile. A second start while one exists returns 409 with its version.</summary>
    public async Task<ProfileDraftView> StartAsync(Actor actor, StartProfileDraftRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var active = await profiles.GetActiveAsync(cancellationToken);
        var mode = request.Mode ?? (active.IsStandard ? ProfileDraftModes.Customize : ProfileDraftModes.Edit);
        var (profileId, name, description, definition) = mode switch
        {
            ProfileDraftModes.Customize => (CustomIdPrefix + Secrets.NewId(16), active.IsStandard ? "Custom profile" : active.Name,
                active.Description, active.IsStandard ? StandardProfile.Definition() : active.Definition.ToJson()),
            ProfileDraftModes.Edit when !active.IsStandard => (active.Id, active.Name, active.Description, active.Definition.ToJson()),
            ProfileDraftModes.Edit => throw new MetashareException(ErrorKind.Conflict, "profile_read_only",
                "The built-in Standard profile is read-only. Choose Customize to start an independent profile."),
            ProfileDraftModes.Standard when active.IsStandard => throw new MetashareException(ErrorKind.Conflict, "profile_already_active",
                "The Standard profile is already active."),
            ProfileDraftModes.Standard => (StandardProfile.Id, StandardProfile.Name, (string?)StandardProfile.Description, StandardProfile.Definition()),
            _ => throw MetashareException.Validation([new FieldError("mode", "invalid_value", "Choose edit, customize, or standard.")]),
        };
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        var existing = await LockDraftAsync(cancellationToken);
        if (existing is not null)
        {
            throw new MetashareException(ErrorKind.Conflict, "profile_draft_exists",
                "A profile draft exists already. Resume it, or discard it first.")
            {
                Details = new Dictionary<string, object?> { ["version"] = existing.Version, ["profileId"] = existing.ProfileId },
            };
        }
        var draft = new ProfileDraftEntity
        {
            ProfileId = profileId,
            Mode = mode,
            BaseProfileId = active.Id,
            BasePublisherRevision = active.PublisherRevision,
            Name = name,
            Description = description,
            Definition = definition.ToJsonString(),
            Version = 1,
            CreatedBy = actor.MemberId,
            CreatedAt = now,
            UpdatedBy = actor.MemberId,
            UpdatedAt = now,
        };
        db.Add(draft);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "profile_drafts_pkey"))
        {
            throw new MetashareException(ErrorKind.Conflict, "profile_draft_exists", "Another Administrator started a profile draft just now. Resume it.");
        }
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(draft);
    }

    /// <summary>
    /// Saves the working copy. The body carries only the name, description, and definition: the ID and the publisher
    /// revision are never accepted. A stale version is refused with 409 <c>profile_draft_conflict</c>.
    /// </summary>
    public async Task<ProfileDraftView> SaveAsync(Actor actor, JsonObject? body, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var errors = new FieldErrors();
        if (body is null)
        {
            throw MetashareException.Validation([new FieldError("", "required", "Send the draft.")]);
        }
        foreach (var (key, _) in body)
        {
            if (key is not ("version" or "name" or "description" or "definition"))
            {
                errors.Add(key, "unknown_field", key is "id" or "publisherRevision"
                    ? "Metashare assigns the profile ID and the publisher revision. They cannot be set."
                    : "The draft has a version, name, description, and definition only.");
            }
        }
        var version = body["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : (int?)null;
        if (version is null)
        {
            errors.Add("version", "required", "Send the draft version this save is based on.");
        }
        if (body["name"] is { } nameNode && (nameNode is not JsonValue n || n.GetValueKind() != JsonValueKind.String))
        {
            errors.Add("name", "invalid_type", "Enter the name as text.");
        }
        if (body["description"] is { } descriptionNode && (descriptionNode is not JsonValue d || d.GetValueKind() != JsonValueKind.String))
        {
            errors.Add("description", "invalid_type", "Enter the description as text.");
        }
        if (body["definition"] is { } definitionNode && definitionNode is not JsonObject)
        {
            errors.Add("definition", "invalid_type", "Send the definition as an object with labels, externalIds, and codes.");
        }
        errors.ThrowIfAny();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        var draft = await LockDraftAsync(cancellationToken) ?? throw NoDraft();
        if (draft.Version != version)
        {
            throw DraftConflict(draft.Version);
        }
        if (draft.Mode == ProfileDraftModes.Standard)
        {
            throw new MetashareException(ErrorKind.Conflict, "profile_read_only", "The built-in Standard profile is read-only.");
        }
        var name = body["name"]?.GetValue<string>() ?? draft.Name;
        var description = body.ContainsKey("description") ? body["description"]?.GetValue<string>() : draft.Description;
        var definition = body["definition"]?.ToJsonString() ?? draft.Definition;
        // A draft may be saved while it is still too long to publish (publication validates the exact limits), but not
        // without bound: the database allows 16 code points for each character of the limit as a backstop, and a
        // save must never reach that check.
        var tooLarge = new List<FieldError>();
        if (name.EnumerateRunes().Count() > 16 * ProfileRules.NameMaxLength)
        {
            tooLarge.Add(new FieldError("name", "length", $"Give the profile a name of 1 to {ProfileRules.NameMaxLength} characters."));
        }
        if (description is not null && description.EnumerateRunes().Count() > 16 * ProfileRules.DescriptionMaxLength)
        {
            tooLarge.Add(new FieldError("description", "length", $"Use at most {ProfileRules.DescriptionMaxLength} characters for the description."));
        }
        if (Encoding.UTF8.GetByteCount(definition) > 512 * 1024)
        {
            tooLarge.Add(new FieldError("definition", "too_large", "This draft is too large to save."));
        }
        if (tooLarge.Count > 0)
        {
            throw MetashareException.Validation(tooLarge);
        }
        var unchanged = name == draft.Name && description == draft.Description
            && JsonNode.DeepEquals(JsonNode.Parse(definition), JsonNode.Parse(draft.Definition));
        if (!unchanged)
        {
            draft.Name = name;
            draft.Description = description;
            draft.Definition = definition;
            draft.Version += 1;
            draft.UpdatedBy = actor.MemberId;
            draft.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return ViewOf(draft);
    }

    public async Task DiscardAsync(Actor actor, int? version, CancellationToken cancellationToken)
    {
        Authorize(actor);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        var draft = await LockDraftAsync(cancellationToken) ?? throw NoDraft();
        if (draft.Version != version)
        {
            throw DraftConflict(draft.Version);
        }
        db.Remove(draft);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ProfilePreviewView> PreviewAsync(Actor actor, ProfilePreviewRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var draft = await db.Set<ProfileDraftEntity>().AsNoTracking().SingleOrDefaultAsync(cancellationToken) ?? throw NoDraft();
        if (draft.Version != request.Version)
        {
            throw DraftConflict(draft.Version);
        }
        var preview = await EvaluateAsync(draft, request.Requirements, cancellationToken);
        return preview.Errors.Count == 0
            ? preview with { PreviewToken = TokenProtector.Protect($"{draft.Version}|{Digest(preview)}") }
            : preview;
    }

    /// <summary>
    /// Publishes the draft: rechecks the whole preview under the settings lock, compares it with the confirmed preview,
    /// writes the profile and its revision, switches the active profile, stores the requirements, audits the change,
    /// revalidates every open proposal, and removes the draft, all in one transaction.
    /// </summary>
    public async Task<ProfilePublishResult> PublishAsync(Actor actor, ProfilePublishRequest request, CancellationToken cancellationToken)
    {
        Authorize(actor);
        var expected = ReadToken(request.PreviewToken, request.Version) ?? throw PreviewOutdated();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await guard.LockAsync(actor, [Permission.ManageShareSettings], cancellationToken);
        // Every setting row FOR UPDATE in key order: contributions read the profile and requirements FOR SHARE in the
        // same order, so they either finish first and are seen by the dependency check or wait for the new profile.
        await settings.LockAllAsync(cancellationToken);
        var draft = await LockDraftAsync(cancellationToken) ?? throw NoDraft();
        if (draft.Version != request.Version)
        {
            throw PreviewOutdated();
        }
        var preview = await EvaluateAsync(draft, request.Requirements, cancellationToken);
        if (preview.Errors.Count > 0)
        {
            throw Blocked(preview.Errors);
        }
        if (Digest(preview) != expected)
        {
            throw PreviewOutdated();
        }

        var now = clock.GetUtcNow();
        var current = await profiles.GetActiveAsync(cancellationToken);
        var next = ProfileRules.Parse(JsonNode.Parse(draft.Definition)).Definition!;
        var auditActor = AuditActor.From(actor);
        if (draft.Mode != ProfileDraftModes.Standard)
        {
            var row = await db.Set<ProfileEntity>().SingleOrDefaultAsync(p => p.Id == draft.ProfileId, cancellationToken);
            if (row is null)
            {
                row = new ProfileEntity { Id = draft.ProfileId, Source = "administrator", CreatedAt = now };
                db.Add(row);
            }
            row.Name = draft.Name.Trim();
            row.Description = string.IsNullOrWhiteSpace(draft.Description) ? null : draft.Description.Trim();
            row.Definition = next.ToJson().ToJsonString();
            row.PublisherRevision = preview.Next.PublisherRevision;
            row.UpdatedAt = now;
            row.PublishedBy = actor.MemberId;
            // The profile row first: the revision references it and EF Core knows no relationship to order them.
            await db.SaveChangesAsync(cancellationToken);
            if (preview.DefinitionChanged)
            {
                db.Add(new ProfileRevisionEntity
                {
                    ProfileId = draft.ProfileId,
                    PublisherRevision = preview.Next.PublisherRevision!.Value,
                    Definition = row.Definition,
                    PublishedAt = now,
                    PublishedBy = actor.MemberId,
                });
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        var changes = new ShareSettingsChanges().Set(ShareSettings.ActiveProfileId, preview.Next.Id);
        var requirements = CatalogRequirements.FromJson(preview.Requirements);
        changes.Set(ShareSettings.CatalogRequirements, requirements.ToJson());
        var applied = await settings.ApplyAsync(changes, actor.MemberId, cancellationToken);
        foreach (var change in applied)
        {
            audit.Administration(AuditActions.SettingChanged, auditActor, "setting", change.Key, [new AuditChange(change.Key, change.Before, change.After)]);
        }
        audit.Administration(AuditActions.ProfilePublished, auditActor, "profile", preview.Next.Id,
            [new AuditChange("publisherRevision", current.PublisherRevision is { } before ? JsonValue.Create(before) : null,
                preview.Next.PublisherRevision is { } after ? JsonValue.Create(after) : null)],
            new { previousProfileId = current.Id, switched = preview.SwitchesProfile, definitionChanged = preview.DefinitionChanged, changes = preview.Changes.Count });
        db.Remove(draft);
        await db.SaveChangesAsync(cancellationToken);

        // Open proposals are revalidated against the new profile; conflicts follow the manual review rule.
        await recheck.RecheckAllOpenAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ProfilePublishResult(preview.Next.Id, preview.Next.PublisherRevision, preview.DefinitionChanged, preview.SwitchesProfile);
    }

    private async Task<ProfilePreviewView> EvaluateAsync(ProfileDraftEntity draft, JsonObject? requestedRequirements, CancellationToken cancellationToken)
    {
        var rules = await profiles.GetRulesAsync(cancellationToken);
        var current = rules.Profile;
        var errors = new List<FieldError>();
        var warnings = new List<ProfileNotice>();
        var draftErrors = DraftErrors(draft, out var next);

        if (draft.BaseProfileId != current.Id || draft.BasePublisherRevision != current.PublisherRevision)
        {
            errors.Add(new FieldError("draft", "profile_draft_outdated",
                "The active profile changed after this draft started. Discard the draft and start again from the current profile."));
        }
        errors.AddRange(draftErrors);
        next ??= current.Definition;

        var switches = draft.ProfileId != current.Id;
        // Changes are always shown against what members and libraries use now.
        var changes = ProfileRules.Changes(current.Definition, next);
        var definitionChanged = switches || !next.SameAs(current.Definition);
        long? nextRevision = draft.Mode switch
        {
            ProfileDraftModes.Standard => null,
            ProfileDraftModes.Customize => 1,
            _ => definitionChanged ? (current.PublisherRevision ?? 0) + 1 : current.PublisherRevision,
        };
        if (!switches)
        {
            // Revisions of the same ID keep code meanings, external systems, and enabled slots.
            errors.AddRange(ProfileRules.CheckCompatible(current.Definition, next).Select(e => e with { Field = $"definition.{e.Field}" }));
        }

        // Records and proposals affected: for a switch everything holding values of the old profile blocks it; for a
        // revision the preview lists what uses the changed entries.
        ProfileDependents dependents;
        if (switches)
        {
            dependents = await dependencies.FindAsync(ProfileDependencies.AllProfileFields, cancellationToken);
            if (dependents.Any)
            {
                errors.Add(new FieldError("profileId", "profile_switch_blocked",
                    $"{dependents.Published.Count} published records, {dependents.Archived.Count} archived records, and {dependents.OpenProposals.Count} open proposals "
                    + "use custom fields, codes, or external IDs of the current profile. Resolve them before switching profiles."));
            }
        }
        else
        {
            var keys = changes.Select(c => c.Key).Select(k => ProfileRules.TryResolve(CodeKey(k), out var type, out var field) && field is not null ? $"{type.ToWire()}.{field}" : null)
                .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            dependents = await dependencies.FindAsync(keys, cancellationToken);
        }

        // Share requirements are applied together with the profile and never dropped silently.
        var requirementImpact = new List<RequirementImpact>();
        JsonObject requirementsJson;
        if (requestedRequirements is not null)
        {
            var (parsed, problems) = CatalogRequirements.Parse(requestedRequirements, next, rules.ArtworkEnabled);
            errors.AddRange(problems.Select(p => p with { Field = $"requirements.{p.Field}" }));
            requirementsJson = parsed?.ToJson() ?? (JsonObject)requestedRequirements.DeepClone();
        }
        else
        {
            requirementsJson = rules.Requirements.ToJson();
            foreach (var type in RecordTypes.All)
            {
                foreach (var field in rules.Requirements.For(type))
                {
                    if (CatalogRequirements.CheckRequirable(type, field, next, rules.ArtworkEnabled) is { } problem)
                    {
                        requirementImpact.Add(new RequirementImpact(type.ToWire(), field, "requirement_unsupported",
                            "The share requires this field, but the new profile does not offer it. Change the requirements together with the profile."));
                        errors.Add(new FieldError($"requirements.{type.ToWire()}", "requirement_unsupported",
                            $"The share requires {field} for new {type.ToCollection()}, which the new profile does not offer ({problem.Code})."));
                    }
                }
            }
        }

        if (definitionChanged && errors.Count == 0)
        {
            warnings.Add(new ProfileNotice("libraries_need_update",
                "Connected libraries need the new profile file. Members can download it from API access or Help → Connect pacanido and install it in pacanido."));
        }
        if (current.IsStandard && switches)
        {
            warnings.Add(new ProfileNotice("leaving_standard",
                "This share leaves the Standard profile. Libraries on other profiles can no longer connect until they install the new profile."));
        }

        var requirementsForForms = CatalogRequirements.FromJson(requirementsJson);
        return new ProfilePreviewView(
            null,
            draft.Version,
            new ProfileIdentity(current.Id, current.PublisherRevision, current.IsStandard),
            new ProfileIdentity(draft.ProfileId, nextRevision, draft.Mode == ProfileDraftModes.Standard),
            switches,
            definitionChanged,
            changes,
            errors,
            warnings,
            new ProfileImpact(dependents.Published, dependents.Archived, dependents.OpenProposals, requirementImpact),
            requirementsJson,
            Forms(next, requirementsForForms));
    }

    /// <summary>The problems of the draft itself: name, description, and the definition format.</summary>
    private static List<FieldError> DraftErrors(ProfileDraftEntity draft, out ProfileDefinition? definition)
    {
        var errors = new List<FieldError>();
        var name = draft.Name.Trim();
        if (name.Length == 0 || AccountRules.CountCharacters(name) > ProfileRules.NameMaxLength)
        {
            errors.Add(new FieldError("name", "length", $"Give the profile a name of 1 to {ProfileRules.NameMaxLength} characters."));
        }
        if (draft.Description is { } description && AccountRules.CountCharacters(description.Trim()) > ProfileRules.DescriptionMaxLength)
        {
            errors.Add(new FieldError("description", "length", $"Use at most {ProfileRules.DescriptionMaxLength} characters for the description."));
        }
        var parsed = ProfileRules.Parse(JsonNode.Parse(draft.Definition));
        errors.AddRange(parsed.Errors.Select(e => e with { Field = $"definition.{e.Field}" }));
        definition = parsed.Definition;
        return errors;
    }

    /// <summary>The fields each contribution form shows under a definition, with labels, codes, and requirements.</summary>
    public static IReadOnlyList<FormView> Forms(ProfileDefinition definition, CatalogRequirements requirements) =>
    [
        .. RecordTypes.All.Select(type => new FormView(
            type.ToWire(),
            [
                .. RecordFields.For(type).Where(f => definition.IsEnabled(type, f)).Select(f => new FormFieldView(
                    f.Name,
                    KindOf(f, null, definition.CodeTable(type, f.Name) is not null),
                    definition.Label(type, f.Name),
                    f.Required || requirements.For(type).Contains(f.Name),
                    f.Kind == FieldKind.ExternalId ? definition.ExternalSystem(type, f.Name) : null,
                    definition.CodeTable(type, f.Name) is { } table ? [.. table.Values.OrderBy(c => c.Value)] : null)),
            ],
            type == RecordType.Video
                ? CreditRoles.All.ToDictionary(r => r, r => definition.Labels.GetValueOrDefault($"credits.{r}") ?? r, StringComparer.Ordinal)
                : null)),
    ];

    private static string KindOf(FieldSpec field, string? group, bool coded = false) => field.Kind switch
    {
        _ when coded => "code",
        FieldKind.Name => "name",
        FieldKind.Text => field.ProfileDependent ? "custom_string" : "text",
        FieldKind.Date => "date",
        FieldKind.Url => "url",
        FieldKind.NameList => "name_list",
        FieldKind.Reference => "reference",
        FieldKind.ReferenceList => "reference_list",
        FieldKind.Credits => "credits",
        FieldKind.Integer => "custom_integer",
        FieldKind.Boolean => "custom_boolean",
        FieldKind.Code => "code",
        FieldKind.ExternalId => "external_id",
        _ => group ?? "text",
    };

    /// <summary>The field key of a change key: <c>people.genderId.3</c> becomes <c>people.genderId</c>.</summary>
    private static string CodeKey(string key)
    {
        var parts = key.Split('.');
        return parts.Length > 2 ? $"{parts[0]}.{parts[1]}" : key;
    }

    private static string Digest(ProfilePreviewView preview) =>
        Secrets.Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(preview with { PreviewToken = null }, DigestOptions))));

    private string? ReadToken(string? token, int? version)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096 || version is null)
        {
            return null;
        }
        try
        {
            var payload = TokenProtector.Unprotect(token);
            var prefix = $"{version}|";
            return payload.StartsWith(prefix, StringComparison.Ordinal) ? payload[prefix.Length..] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private Task<ProfileDraftEntity?> LockDraftAsync(CancellationToken cancellationToken) =>
        db.Set<ProfileDraftEntity>().FromSql($"SELECT * FROM profile_drafts WHERE id = 1 FOR UPDATE").SingleOrDefaultAsync(cancellationToken);

    private static ProfileDraftView ViewOf(ProfileDraftEntity draft)
    {
        var errors = DraftErrors(draft, out _);
        return new ProfileDraftView(draft.Version, draft.ProfileId, draft.Mode, draft.BaseProfileId, draft.BasePublisherRevision, draft.Name,
            draft.Description, JsonNode.Parse(draft.Definition)!.AsObject(), errors, draft.Mode == ProfileDraftModes.Standard, draft.UpdatedAt, draft.UpdatedBy);
    }

    private static void Authorize(Actor actor)
    {
        actor.RequireWeb();
        actor.Require(Permission.ManageShareSettings);
    }

    private static MetashareException NoDraft() =>
        new(ErrorKind.NotFound, "profile_draft_not_found", "There is no profile draft. Choose Customize or Edit to start one.");

    private static MetashareException DraftConflict(int current) =>
        new(ErrorKind.Conflict, "profile_draft_conflict", "Another Administrator changed this draft. Load the latest version first.")
        {
            Details = new Dictionary<string, object?> { ["currentVersion"] = current },
        };

    private static MetashareException PreviewOutdated() =>
        new(ErrorKind.Conflict, "preview_outdated", "The draft, the active profile, or the affected catalog changed since the preview. Preview again before publishing.");

    private static MetashareException Blocked(IReadOnlyList<FieldError> errors) =>
        new(ErrorKind.Conflict, "profile_change_blocked", "The profile change cannot be applied. Nothing was changed.", errors);
}
