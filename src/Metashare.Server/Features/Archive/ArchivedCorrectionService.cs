using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.History;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>
/// One profile-dependent field of an archived record as the correction screen shows it. <c>correction</c> is
/// <c>set_or_remove</c> for an external ID slot the profile maps (its <c>system</c> names the source) and <c>remove</c>
/// for every other profile value, which can only be removed.
/// </summary>
public sealed record ArchivedCorrectionField(
    string Field,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? System,
    JsonNode? Value,
    bool Enabled,
    string Correction);

/// <summary>The profile-dependent fields of an archived record, with the archival they leave unchanged.</summary>
public sealed record ArchivedCorrectionView(
    string RecordId, string Type, int Revision, DateTimeOffset ArchivedAt, string Cause, bool Locked, IReadOnlyList<ArchivedCorrectionField> Fields);

/// <summary>
/// A correction of an archived record. <c>fields</c> maps a profile-dependent field to its new value, or to null to
/// remove the value. Only external IDs can take a new value. <c>revision</c> is the archived revision the screen showed.
/// </summary>
public sealed record ArchivedCorrectionRequest(string? Reason, int? Revision, JsonObject? Fields);

public sealed record ArchivedCorrectionResult(string RecordId, int Revision, IReadOnlyList<string> Changed);

/// <summary>
/// Archived corrections (vision: profile changes; case M3-18): a Moderator or Administrator removes obsolete profile
/// values or corrects a mistaken external ID of an archived record without republishing it. The correction is a direct
/// moderation action through <see cref="DirectModeration"/> with a written reason, whatever the setting for direct
/// publication says. It respects record locks (an open reactivation request holds the record), writes a new archived
/// revision that the 30-day history rule covers, and preserves the archival date, reason, and the video's OSHash
/// reservations. External ID claims follow the document in the same transaction: the record gives up the IDs it no
/// longer holds and claims the new ones, and the primary key of <c>record_external_ids</c> decides a race with another
/// correction, proposal, or publication (409 <c>external_id_taken</c>).
/// </summary>
public sealed class ArchivedCorrectionService(
    MetashareDbContext db,
    DirectModeration moderation,
    RecordLockService locks,
    ProfileStore profiles,
    ExternalIdClaimService claims,
    HistoryTimers timers,
    ArchiveService archive,
    ContentReports.ContentRestrictions restrictions)
{
    public const string FieldNotCorrectable = "field_not_correctable";
    public const string RemovalOnly = "removal_only";
    public const string RecordChanged = "record_changed";

    public const string SetOrRemove = "set_or_remove";
    public const string Remove = "remove";

    public async Task<ArchivedCorrectionView> GetAsync(Actor actor, string recordId, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken);
        if (record is null || record.State != RecordStates.Archived)
        {
            throw ArchiveQueries.NotInArchive();
        }
        var archival = await archive.CurrentAsync(recordId, cancellationToken) ?? throw ArchiveQueries.NotInArchive();
        var profile = (await profiles.GetActiveAsync(cancellationToken)).Definition;
        var type = RecordTypes.Parse(record.Type);
        var document = JsonNode.Parse(record.Document)!.AsObject();
        var fields = new List<ArchivedCorrectionField>();
        foreach (var spec in RecordFields.ProfileDependent(type))
        {
            var value = document[spec.Name];
            var system = spec.Kind == FieldKind.ExternalId ? profile.ExternalSystem(type, spec.Name) : null;
            var enabled = profile.IsEnabled(type, spec);
            // Every value held is listed; an empty external ID slot the profile maps can receive a correction.
            if (value is null && system is null)
            {
                continue;
            }
            fields.Add(new ArchivedCorrectionField(spec.Name, spec.Kind.ToString().ToLowerInvariant(), profile.Label(type, spec.Name), system,
                value?.DeepClone(), enabled, system is not null ? SetOrRemove : Remove));
        }
        var locked = await db.Set<RecordLockEntity>().AnyAsync(l => l.RecordId == recordId, cancellationToken);
        return new ArchivedCorrectionView(record.Id, record.Type, record.Revision, archival.ArchivedAt, archival.Cause, locked, fields);
    }

    public async Task<ArchivedCorrectionResult> CorrectAsync(Actor actor, string recordId, ArchivedCorrectionRequest request, CancellationToken cancellationToken)
    {
        DirectModeration.RequireModerator(actor);
        var errors = new FieldErrors();
        if (request.Revision is null)
        {
            errors.Add("revision", "required", "State the archived revision the correction applies to.");
        }
        if (request.Fields is null || request.Fields.Count == 0)
        {
            errors.Add("fields", "required", "Choose at least one profile value to correct or remove.");
        }
        errors.ThrowIfAny();
        var setsExternalId = request.Fields!.Any(p => p.Value is not null);
        var action = setsExternalId ? ModerationActions.CorrectArchivedExternalId : ModerationActions.RemoveArchivedProfileValues;
        return await moderation.RunAsync(actor, action, request.Reason, "record", recordId, async context =>
        {
            // The record row first: a reactivation, retention cleanup, or another correction serializes on it.
            await locks.LockRowsAsync([recordId], cancellationToken);
            var record = await db.Set<RecordEntity>().SingleOrDefaultAsync(r => r.Id == recordId, cancellationToken);
            if (record is null || record.State != RecordStates.Archived)
            {
                throw ArchiveQueries.NotInArchive();
            }
            if (await db.Set<RecordLockEntity>().AnyAsync(l => l.RecordId == recordId, cancellationToken))
            {
                throw RecordLockService.Locked([recordId]);
            }
            if (record.Revision != request.Revision)
            {
                throw new MetashareException(ErrorKind.Conflict, RecordChanged,
                    "The archived record changed since it was shown. Open it again and repeat the correction.");
            }
            var type = RecordTypes.Parse(record.Type);
            var profile = (await profiles.GetActiveAsync(cancellationToken)).Definition;
            var current = JsonNode.Parse(record.Document)!.AsObject();
            var corrected = Apply(type, current, request.Fields!, profile);
            // A correction never brings back a value a reviewer hid: restrictions are read again after the row lock.
            var reintroduced = RestrictedContent.Reintroduced(type, corrected, current, (await restrictions.FreshAsync(cancellationToken)).For(recordId));
            if (reintroduced.Count > 0)
            {
                throw MetashareException.Validation([.. reintroduced.Select(field => new FieldError($"fields.{field}", ProposalEvaluator.ContentRestricted,
                    "This value was hidden after a content report. It cannot be set again; enter different content."))]);
            }

            // Claims: report a taken or pending ID with the usual codes, then let the primary key decide any race.
            var issue = (await claims.CheckAsync([new ClaimCandidate(recordId, type, ProposalAction.Edit, corrected, current)], profile, null, cancellationToken))
                .FirstOrDefault();
            if (issue is not null)
            {
                throw new MetashareException(ErrorKind.Conflict, issue.Code, issue.Message)
                {
                    Details = new Dictionary<string, object?> { ["field"] = issue.Field, ["recordId"] = recordId, ["holder"] = issue.Holder },
                };
            }
            var document = RecordDocuments.FromJson(type, corrected);
            await claims.WriteRecordsAsync([recordId], [(recordId, document)], profile, cancellationToken);

            // A new archived revision with the moderator as author; the superseded one expires after 30 days.
            var now = context.Now;
            var previous = record.Revision;
            record.Revision += 1;
            record.Document = RecordDocuments.Serialize(document);
            record.UpdatedAt = now;
            db.Add(new RecordRevisionEntity
            {
                RecordId = recordId,
                Revision = record.Revision,
                Document = record.Document,
                Kind = RevisionKinds.Direct,
                AuthorId = context.Actor.MemberId,
                PublishedAt = now,
            });
            await db.SaveChangesAsync(cancellationToken);
            await timers.ScheduleRevisionExpiryAsync([(recordId, previous)], cancellationToken);
            var changed = request.Fields!.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
            return new ModerationOutcome<ArchivedCorrectionResult>(
                new ArchivedCorrectionResult(recordId, record.Revision, changed), new { revision = record.Revision, fields = changed });
        }, cancellationToken);
    }

    /// <summary>
    /// The archived document with the corrections applied. Only profile-dependent fields can change; only external IDs
    /// take a new value, validated like any external ID (exact, never blank, at most 36 characters, unique among the
    /// record's slots, mapped by the profile). Unchanged fields stay exactly as archived, even when current rules would
    /// reject them, because the record is not republished.
    /// </summary>
    private static JsonObject Apply(RecordType type, JsonObject current, JsonObject changes, Core.Profiles.ProfileDefinition profile)
    {
        var errors = new FieldErrors();
        var corrected = current.DeepClone().AsObject();
        foreach (var (name, value) in changes)
        {
            var path = $"fields.{name}";
            var spec = RecordFields.Find(type, name);
            if (spec is null || !spec.ProfileDependent)
            {
                errors.Add(path, FieldNotCorrectable, "Only profile values can be corrected in the archive. Other changes need a reactivation.");
                continue;
            }
            if (value is null)
            {
                if (current[name] is null)
                {
                    errors.Add(path, "no_changes", "This field holds no value to remove.");
                }
                corrected.Remove(name);
                continue;
            }
            if (spec.Kind != FieldKind.ExternalId)
            {
                errors.Add(path, RemovalOnly, "This profile value can only be removed from an archived record. Other changes need a reactivation.");
                continue;
            }
            corrected[name] = value.DeepClone();
        }
        errors.ThrowIfAny();

        var validated = RecordValidator.Validate(type, corrected, new ValidationContext(profile, current));
        var changedNames = changes.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var issue in validated.Errors.Where(e => e.Field is { } field && (changedNames.Contains(field) || e.Code == "duplicate_external_id")))
        {
            errors.Add($"fields.{issue.Field}", issue.Code, issue.Message);
        }
        foreach (var (name, value) in changes.Where(p => p.Value is not null))
        {
            if (JsonNode.DeepEquals(current[name], value))
            {
                errors.Add($"fields.{name}", "no_changes", "This external ID is already stored. Enter the corrected ID.");
            }
        }
        errors.ThrowIfAny();
        return corrected;
    }
}
