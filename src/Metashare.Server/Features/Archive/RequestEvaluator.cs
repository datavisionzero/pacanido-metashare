using System.Text.Json.Nodes;
using Metashare.Core.Accounts;
using Metashare.Core.Catalog;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Archive;

/// <summary>The current archival of a record as the evaluation needs it.</summary>
public sealed record ArchivalState(string Cause, DateTimeOffset? RetainUntil)
{
    /// <summary>A video archived after losing its last valid version needs a new valid, unblocked OSHash to return.</summary>
    public bool RequiresOshash => Cause == ArchiveCauses.LastVersionLost;
}

/// <summary>
/// Evaluates archival and reassignment requests with the same rules for preview, submission, revision, and approval
/// (decision record 0019). Each request covers a single record and stands alone in its proposal. An archival request
/// needs a published record, an explanation, no published record that links to a non-video record, and no other open
/// archival request for the record. A reassignment request needs a published target video, an explanation, exactly
/// one OSHash that is reserved for a version of an archived video, room for one more version on the target, and no
/// other open request for the hash. Neither changes a document or locks the record. Also reads the archival states
/// that reactivation needs.
/// </summary>
public sealed class RequestEvaluator(MetashareDbContext db)
{
    public const string NotAlone = "request_not_alone";
    public const string HashNotReserved = "hash_not_reserved";

    private static readonly HashSet<string> ReassignmentMembers = new(StringComparer.Ordinal) { "oshash", "label" };

    public async Task<EvaluatedProposal> EvaluateAsync(
        IReadOnlyList<ProposalItem> items, string outcome, EvaluationOptions? options, CancellationToken cancellationToken)
    {
        options ??= new EvaluationOptions();
        var errors = new List<PreviewIssue>();
        if (items.Count != 1)
        {
            foreach (var request in items.Where(i => i.Action.IsStandaloneRequest()))
            {
                errors.Add(new PreviewIssue(NotAlone, "An archival or reassignment request covers a single record. Submit it on its own.", request.Ref));
            }
            return new EvaluatedProposal(outcome, [], [], errors, items, [], [], new Dictionary<string, LinkedRecordView>());
        }

        var item = items[0];
        var explanation = item.Explanation?.Trim();
        if (string.IsNullOrEmpty(explanation))
        {
            errors.Add(new PreviewIssue("required", item.Action == ProposalAction.Archive
                ? "Explain why this record should be archived."
                : "Explain why the OSHash belongs to this video.", item.Ref, "explanation"));
        }
        else if (AccountRules.CountCharacters(explanation) > CatalogLimits.ExplanationMaxLength)
        {
            errors.Add(new PreviewIssue("length", $"Use at most {CatalogLimits.ExplanationMaxLength:N0} characters for the explanation.", item.Ref, "explanation"));
        }
        var record = await db.Set<RecordEntity>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == item.Ref, cancellationToken);
        var title = record is null || record.State == RecordStates.Deleted ? "" : RecordDocuments.Deserialize(RecordTypes.Parse(record.Type), record.Document).Label;
        PreviewRecord view;
        ProposalItem normalized;
        if (item.Action == ProposalAction.Archive)
        {
            normalized = item with { Explanation = explanation, Document = [] };
            view = new PreviewRecord(item.Ref, item.Type.ToWire(), item.Action.ToWire(), item.Action.Label(), title, []);
            if (record is null || record.Type != item.Type.ToWire() || record.State != RecordStates.Published)
            {
                errors.Add(record?.State == RecordStates.Archived && record.Type == item.Type.ToWire()
                    ? new PreviewIssue(ArchiveService.AlreadyArchived, "This record is already archived.", item.Ref)
                    : new PreviewIssue("record_not_found", "This record does not exist or is not published.", item.Ref));
            }
            else
            {
                if (item.Type != RecordType.Video && (await ArchiveService.PublishedReferrersAsync(db, item.Ref, cancellationToken)).Count > 0)
                {
                    errors.Add(new PreviewIssue(ArchiveService.RecordReferenced,
                        "Published records still link to this record, so it cannot be archived. Links from archived records do not count.", item.Ref));
                }
                if (await db.Set<RequestClaimEntity>().AnyAsync(
                    c => c.Kind == RequestClaimKinds.Archival && c.RecordId == item.Ref && c.SubmissionId != options.Submission, cancellationToken))
                {
                    errors.Add(new PreviewIssue(RequestClaims.ArchivalRequestOpen,
                        "An archival request for this record is already open and awaits review. A second request is not needed.", item.Ref));
                }
            }
        }
        else
        {
            var (version, versionView) = await EvaluateReassignmentAsync(item, record, options, errors, cancellationToken);
            normalized = item with { Explanation = explanation, Document = [], Versions = version is null ? item.Versions : [version] };
            view = new PreviewRecord(item.Ref, item.Type.ToWire(), item.Action.ToWire(), item.Action.Label(), title, [],
                versionView is null ? null : [versionView]);
        }
        return new EvaluatedProposal(outcome, [view], [], errors, [normalized], [], [], new Dictionary<string, LinkedRecordView>());
    }

    private async Task<(JsonObject? Version, ProposedVersionView? View)> EvaluateReassignmentAsync(
        ProposalItem item, RecordEntity? target, EvaluationOptions options, List<PreviewIssue> errors, CancellationToken cancellationToken)
    {
        var input = item.Versions is [JsonObject first] ? first : [];
        foreach (var name in input.Select(p => p.Key).Where(k => !ReassignmentMembers.Contains(k)))
        {
            errors.Add(new PreviewIssue("not_allowed", "A reassignment moves the file with its technical details. Name only the OSHash and an optional label.", item.Ref, $"versions[0].{name}"));
        }
        var (parsed, issues) = VersionRules.Validate(
            input["oshash"] is JsonValue h && h.TryGetValue<string>(out var hashText) ? hashText : null,
            input["label"] is JsonValue l && l.TryGetValue<string>(out var labelText) ? labelText : null,
            null, null, null, null);
        errors.AddRange(issues.Select(i => new PreviewIssue(i.Code, i.Message, item.Ref, $"versions[0].{i.Field}")));
        if (target is null || target.Type != RecordType.Video.ToWire() || target.State != RecordStates.Published)
        {
            errors.Add(new PreviewIssue("record_not_found", "Choose a published video to receive the OSHash.", item.Ref));
        }
        if (issues.Count > 0)
        {
            return (null, null);
        }
        var normalized = new JsonObject { ["oshash"] = parsed.Oshash };
        if (parsed.Label is { } label)
        {
            normalized["label"] = label;
        }

        var association = await db.Set<HashAssociationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.Algorithm == OsHash.Algorithm && a.Hash == parsed.Oshash && a.State == AssociationStates.Live, cancellationToken);
        var sourceState = association is null ? null : await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => r.Id == association.VideoId).Select(r => r.State).SingleOrDefaultAsync(cancellationToken);
        if (association is null || sourceState != RecordStates.Archived)
        {
            errors.Add(new PreviewIssue(HashNotReserved, association is null
                ? "This OSHash is not reserved. Add it to the video as a new file version instead."
                : "This OSHash belongs to a published video. Report the match if it is wrong.", item.Ref, "versions[0].oshash"));
            return (normalized, new ProposedVersionView(parsed.Oshash, parsed.Label, null, null, null, null, "reassign"));
        }
        var source = await db.Set<VideoVersionEntity>().AsNoTracking()
            .SingleAsync(v => v.VideoId == association.VideoId && v.Id == association.VersionId, cancellationToken);
        if (target is not null && target.State == RecordStates.Published)
        {
            var count = await db.Set<VideoVersionEntity>().CountAsync(v => v.VideoId == target.Id && v.State == VersionStates.Published, cancellationToken);
            if (!VersionLimit.Fits(count, 1))
            {
                errors.Add(new PreviewIssue("version_limit_reached",
                    $"The target video {target.Id} already has {count} file versions. A video can have at most {CatalogLimits.MaxVersionsPerVideo}, so nothing was changed.", item.Ref, "versions"));
            }
        }
        if (await db.Set<RequestClaimEntity>().AnyAsync(
            c => c.Kind == RequestClaimKinds.Reassignment && c.Hash == parsed.Oshash && c.SubmissionId != options.Submission, cancellationToken))
        {
            errors.Add(new PreviewIssue(RequestClaims.ReassignmentRequestOpen,
                "A reassignment request for this OSHash is already open and awaits review. Only one can be open at a time.", item.Ref, "versions[0].oshash"));
        }
        return (normalized, new ProposedVersionView(parsed.Oshash, parsed.Label ?? source.Label, source.FileSize, source.Width, source.Height, source.DurationSeconds, "reassign"));
    }

    /// <summary>The current archival of each archived record among <paramref name="recordIds"/>.</summary>
    public async Task<IReadOnlyDictionary<string, ArchivalState>> ArchivalStatesAsync(IReadOnlyCollection<string> recordIds, CancellationToken cancellationToken)
    {
        if (recordIds.Count == 0)
        {
            return new Dictionary<string, ArchivalState>(StringComparer.Ordinal);
        }
        var ids = recordIds.Distinct(StringComparer.Ordinal).ToArray();
        return await db.Set<RecordArchivalEntity>().AsNoTracking()
            .Where(a => ids.Contains(a.RecordId) && a.EndedAt == null)
            .ToDictionaryAsync(a => a.RecordId, a => new ArchivalState(a.Cause, a.RetainUntil), StringComparer.Ordinal, cancellationToken);
    }
}
