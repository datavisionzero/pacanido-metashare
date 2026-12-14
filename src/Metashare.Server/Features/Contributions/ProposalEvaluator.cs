using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>A finding of the preview: <c>ref</c> names the record and <c>field</c> the field, when they apply.</summary>
public sealed record PreviewIssue(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ref = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field = null);

/// <summary>One record of a comparison. <c>label</c> is <c>New</c> or <c>Edit</c>.</summary>
public sealed record PreviewRecord(string Ref, string Type, string Action, string Label, string Title, IReadOnlyList<FieldChange> Changes);

public static class ProposalOutcomes
{
    public const string SubmitForReview = "submit_for_review";
    public const string PublishNow = "publish_now";
}

/// <summary>
/// The evaluation of a proposal against the current catalog: the comparison per record, validation errors and
/// warnings, the normalized items, and whether confirming will publish or submit for review.
/// </summary>
public sealed record EvaluatedProposal(
    string Outcome,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<PreviewIssue> Warnings,
    IReadOnlyList<PreviewIssue> Errors,
    IReadOnlyList<ProposalItem> NormalizedItems)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>A digest of the outcome and comparison. A preview token is valid only while it stays the same.</summary>
    public string ComparisonDigest()
    {
        var json = JsonSerializer.Serialize(new { Outcome, Records }, JsonOptions);
        return Secrets.Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>Turns the errors into the exception the entry points report, or does nothing when there are none.</summary>
    public void ThrowIfInvalid()
    {
        if (Errors.Count == 0)
        {
            return;
        }
        var locked = Errors.Where(e => e.Code == ProposalEvaluator.RecordLocked).Select(e => e.Ref).Distinct().ToList();
        if (locked.Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, "records_locked",
                "Another open submission is changing one or more of these records. Try again after it is decided.")
            {
                Details = new Dictionary<string, object?> { ["recordIds"] = locked },
            };
        }
        var outdated = Errors.Where(e => e.Code == ProposalEvaluator.BaseRevisionOutdated).Select(e => e.Ref).Distinct().ToList();
        if (outdated.Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, "base_revision_outdated",
                "One or more records changed since this proposal started. Start again from the latest published record.")
            {
                Details = new Dictionary<string, object?> { ["recordIds"] = outdated },
            };
        }
        throw MetashareException.Validation([.. Errors.Select(e => new FieldError(
            e.Ref is null ? e.Field ?? "items" : e.Field is null ? e.Ref : $"{e.Ref}.{e.Field}", e.Code, e.Message))]);
    }
}

/// <summary>
/// Evaluates proposals with the same rules for preview, submission, direct publication, and approval. It reads the
/// current published state; callers that publish run it inside their transaction after locking the affected rows.
/// </summary>
public sealed class ProposalEvaluator(MetashareDbContext db)
{
    public const string RecordLocked = "record_locked";
    public const string BaseRevisionOutdated = "base_revision_outdated";

    /// <summary>Whether confirming a proposal publishes it now or submits it for review.</summary>
    public static string OutcomeFor(Actor actor, ShareSettingsSnapshot settings) =>
        actor.Can(Permission.PublishOwnEditsDirectly) && settings.Get(ShareSettings.DirectPublicationForTrustedRoles)
            ? ProposalOutcomes.PublishNow
            : ProposalOutcomes.SubmitForReview;

    /// <param name="items">The proposal.</param>
    /// <param name="outcome">The outcome to report.</param>
    /// <param name="lockOwner">A submission whose own locks do not count as conflicts.</param>
    /// <param name="cancellationToken">Cancels the queries.</param>
    public async Task<EvaluatedProposal> EvaluateAsync(
        IReadOnlyList<ProposalItem> items, string outcome, Guid? lockOwner, CancellationToken cancellationToken)
    {
        var editIds = items.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).ToArray();
        var current = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => editIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        var locks = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => editIds.Contains(l.RecordId))
            .ToDictionaryAsync(l => l.RecordId, l => l.SubmissionId, StringComparer.Ordinal, cancellationToken);

        var errors = new List<PreviewIssue>();
        var warnings = new List<PreviewIssue>();
        var records = new List<PreviewRecord>();
        var normalized = new List<ProposalItem>();
        var names = new List<(ProposalItem Item, string Scope, string Key)>();

        foreach (var item in items)
        {
            var validated = RecordValidator.Validate(item.Type, item.Document);
            errors.AddRange(validated.Errors.Select(e => new PreviewIssue(e.Code, e.Message, item.Ref, e.Field)));
            warnings.AddRange(validated.Warnings.Select(w => new PreviewIssue(w.Code, w.Message, item.Ref, w.Field)));

            RecordDocument? before = null;
            if (item.Action == ProposalAction.Edit)
            {
                if (!current.TryGetValue(item.Ref, out var record) || record.State != RecordStates.Published
                    || record.Type != item.Type.ToWire())
                {
                    errors.Add(new PreviewIssue("record_not_found", "This record does not exist or is not published.", item.Ref));
                }
                else
                {
                    before = RecordDocuments.Deserialize(item.Type, record.Document);
                    if (record.Revision != item.BaseRevision)
                    {
                        errors.Add(new PreviewIssue(BaseRevisionOutdated,
                            "This record changed after the proposal started. Start again from the latest published record.", item.Ref));
                    }
                    if (locks.TryGetValue(item.Ref, out var owner) && owner != lockOwner)
                    {
                        errors.Add(new PreviewIssue(RecordLocked,
                            "Another open submission is changing this record. It can be edited again after that submission is decided.", item.Ref));
                    }
                }
            }

            var changes = RecordComparison.Compare(before, validated.Document);
            if (item.Action == ProposalAction.Edit && before is not null && changes.Count == 0)
            {
                errors.Add(new PreviewIssue("no_changes", "This edit changes nothing. Change a field or remove the record from the proposal.", item.Ref));
            }
            records.Add(new PreviewRecord(
                item.Ref, item.Type.ToWire(), item.Action.ToWire(), item.Action == ProposalAction.Create ? "New" : "Edit",
                validated.Document.Label, changes));
            normalized.Add(item with { Document = validated.Document.ToJson() });
            if (validated.IsValid && UniqueNames.ScopeFor(validated.Document) is { } scope)
            {
                names.Add((item, scope, UniqueNames.KeyFor(validated.Document)));
            }
        }

        foreach (var group in names.GroupBy(n => (n.Scope, n.Key)).Where(g => g.Count() > 1))
        {
            foreach (var (item, _, _) in group.Skip(1))
            {
                errors.Add(new PreviewIssue("name_taken", "Another record in this proposal already uses this name.", item.Ref, item.Type.PrimaryField()));
            }
        }
        if (names.Count > 0)
        {
            var scopes = names.Select(n => n.Scope).Distinct().ToArray();
            var keys = names.Select(n => n.Key).Distinct().ToArray();
            var taken = await db.Set<RecordNameEntity>().AsNoTracking()
                .Where(n => n.UniqueScope != null && scopes.Contains(n.UniqueScope) && keys.Contains(n.UniqueKey!) && !editIds.Contains(n.RecordId))
                .Select(n => new { n.UniqueScope, n.UniqueKey })
                .ToListAsync(cancellationToken);
            foreach (var (item, scope, key) in names)
            {
                if (taken.Any(t => t.UniqueScope == scope && t.UniqueKey == key))
                {
                    errors.Add(new PreviewIssue("name_taken",
                        "A published record of this type already uses this name. Names are unique regardless of case.", item.Ref, item.Type.PrimaryField()));
                }
            }
        }

        return new EvaluatedProposal(outcome, records, warnings, errors, normalized);
    }
}
