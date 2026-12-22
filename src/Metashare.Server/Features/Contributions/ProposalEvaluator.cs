using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Access;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Core.Settings;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Images;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Contributions;

/// <summary>
/// A finding of the preview: <c>ref</c> names the record and <c>field</c> the field, when they apply. An
/// <c>archived_reference</c> names its <c>target</c>, so an editor need not parse the field path.
/// </summary>
public sealed record PreviewIssue(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ref = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Profiles.ClaimHolder? Holder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ArchivedReferenceTarget? Target = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId = null)
{
    /// <summary>
    /// For a <c>hash_conflict</c>: the live association that holds the hash. Internal only; the entry points flag the
    /// member's claim on it (<see cref="HashModeration.ConflictClaims"/>) and report <see cref="Claim"/> instead.
    /// </summary>
    [JsonIgnore]
    public long? ConflictAssociation { get; init; }

    /// <summary>For a <c>hash_conflict</c> in a preview: the claim flagged for reviewers and the match that holds the hash.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HashModeration.HashClaim? Claim { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConflictingMatch? Match { get; init; }
}

public sealed record ConflictingMatch(string VideoId, string VersionId, string NextStep);

/// <summary>
/// The archived record a link points to: its ID, type, and primary name (Contributors may open it by ID during a
/// duplicate check), whether a reactivation can be requested for it now, and, when it cannot, why
/// (<c>reactivation_open</c> while another submission reactivates it, <c>archive_expired</c> once its retention passed).
/// Only non-video records are link targets, so a reactivation never needs a new OSHash here.
/// </summary>
public sealed record ArchivedReferenceTarget(
    string RecordId,
    string Type,
    string Name,
    bool ReactivationAvailable,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReactivationUnavailable = null);

/// <summary>
/// A file version of the proposal and what publication will do with it: <c>new</c>, <c>already_live</c> on this video,
/// <c>remove</c> for a published version the edit deletes, or <c>correct</c> for a published version whose label or
/// technical details the edit corrects (both with its <c>versionId</c>). For a correction the values are the proposed
/// ones, <c>published</c> holds the published values, and <c>changedFields</c> names what changes (<c>label</c>,
/// <c>fileSize</c>, <c>resolution</c>, <c>durationSeconds</c>).
/// </summary>
public sealed record ProposedVersionView(
    string Oshash,
    string? Label,
    long? FileSize,
    int? Width,
    int? Height,
    double? DurationSeconds,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? VersionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VersionDetailsView? Published = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ChangedFields = null);

/// <summary>The published label and technical details of a file version.</summary>
public sealed record VersionDetailsView(string? Label, long? FileSize, int? Width, int? Height, double? DurationSeconds)
{
    public static VersionDetailsView Of(VersionValues values) => new(values.Label, values.FileSize, values.Width, values.Height, values.DurationSeconds);
}

/// <summary>The statuses of <see cref="ProposedVersionView"/>.</summary>
public static class ProposedVersionStatuses
{
    public const string New = "new";
    public const string AlreadyLive = "already_live";
    public const string Remove = "remove";
    public const string Correct = "correct";
}

/// <summary>What a proposal does beyond its field changes.</summary>
public static class ProposalConsequences
{
    /// <summary>The edit removes the video's last valid version, so publication archives the video in the same transaction.</summary>
    public const string ArchiveLastVersionLost = "archive_last_version_lost";
}

/// <summary>
/// One record of a comparison. <c>label</c> is <c>New</c> or <c>Edit</c>. <c>consequence</c> names a final consequence
/// such as <see cref="ProposalConsequences.ArchiveLastVersionLost"/>.
/// </summary>
public sealed record PreviewRecord(
    string Ref,
    string Type,
    string Action,
    string Label,
    string Title,
    IReadOnlyList<FieldChange> Changes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProposedVersionView>? Versions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Consequence = null);

/// <summary>
/// A potential duplicate. For a published match <c>recordId</c>, <c>name</c> (its primary name), and
/// <c>matchedName</c> identify the record. For another member's pending submission only the kind and the next step are
/// disclosed; <c>submissionId</c> is kept for reviewers and never shown to authors.
/// </summary>
public sealed record DuplicateMatch(
    string Kind,
    string Strength,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MatchedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NextStep = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SubmissionId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RequiresOshash = null);

/// <summary>The potential duplicates of one proposed record, whether an explanation is required, and the explanation.</summary>
public sealed record DuplicateFlag(
    string Ref,
    string Type,
    string ProposedName,
    bool ExplanationRequired,
    string? Explanation,
    IReadOnlyList<DuplicateMatch> Matches)
{
    /// <summary>The flag as an author may see it: pending matches without the submission.</summary>
    public DuplicateFlag ForAuthor() => this with { Matches = [.. Matches.Select(m => m with { SubmissionId = null })] };
}

/// <summary>A published record a proposal links to, so clients can show names instead of IDs.</summary>
public sealed record LinkedRecordView(string Type, string Name);

public static class ProposalOutcomes
{
    public const string SubmitForReview = "submit_for_review";
    public const string PublishNow = "publish_now";
}

public static class DuplicateKinds
{
    public const string Published = "published_record";
    public const string Pending = "pending_submission";
    public const string RetryAfterReview = "retry_after_review";

    /// <summary>An archived record of the same type. The author can request its reactivation or explain the difference.</summary>
    public const string Archived = "archived_record";

    public const string RequestReactivation = "request_reactivation";
}

/// <summary>
/// Inputs beyond the items: the submission whose own locks and names do not count, the comparison data of a draft
/// per reference, the author's conflict resolutions, and the author, whose own uploads the proposal may reference
/// (for a submission the evaluator reads its author when none is given). <c>MergeRewrite</c> marks the moderation write
/// of a merge of published duplicates: it asks for no duplicate explanations and respects record locks like every
/// other write, so a locked record is never rewritten (decision record 0020).
/// </summary>
public sealed record EvaluationOptions(
    Guid? Submission = null,
    IReadOnlyDictionary<string, DraftBase>? Bases = null,
    IReadOnlyList<MergeResolution>? Resolutions = null,
    string? ProfileContext = null,
    Guid? AuthorId = null,
    bool MergeRewrite = false,
    bool SkipPendingDuplicates = false,
    bool RepresentationCheckedAfterWrite = false);

/// <summary>The comparison data a draft keeps for one edited record: the base revision and the tracked base fields.</summary>
public sealed record DraftBase(int Revision, JsonObject Fields);

/// <summary>
/// The merge of one edited record with the latest published state. <c>Corrections</c> are the item's version
/// corrections merged with the published versions and rebased on them (null when none remain).
/// </summary>
public sealed record CatalogMerge(string Ref, int BaseRevision, int CurrentRevision, JsonObject Merged, IReadOnlyList<MergeConflict> Conflicts, JsonArray? Corrections = null);

/// <summary>
/// The evaluation of a proposal against the current catalog: the comparison per record, validation errors and
/// warnings, the normalized items with temporary references unresolved, merge conflicts, potential duplicates, and
/// whether confirming will publish or submit for review.
/// </summary>
public sealed record EvaluatedProposal(
    string Outcome,
    IReadOnlyList<PreviewRecord> Records,
    IReadOnlyList<PreviewIssue> Warnings,
    IReadOnlyList<PreviewIssue> Errors,
    IReadOnlyList<ProposalItem> NormalizedItems,
    IReadOnlyList<MergeConflict> Conflicts,
    IReadOnlyList<DuplicateFlag> Duplicates,
    IReadOnlyDictionary<string, LinkedRecordView> LinkedRecords,
    string ProfileId = Metashare.Core.Profiles.StandardProfile.Id,
    long? ProfileRevision = null,
    IReadOnlyList<PreviewIssue>? Improvements = null)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// The published document that would break pacanido's schema or a size limit, when that is the proposal's only
    /// problem. It is also an error; submission refuses with its own code and details, as publication does.
    /// </summary>
    [JsonIgnore]
    public Catalog.RepresentationProblem? Representation { get; init; }

    /// <summary>Whether any flagged record carries a potential duplicate.</summary>
    public bool HasPotentialDuplicates => Duplicates.Count > 0;

    /// <summary>The record IDs that publication would archive because they lose their last valid version.</summary>
    public IReadOnlyList<string> ArchivedRefs =>
        [.. Records.Where(r => r.Consequence == ProposalConsequences.ArchiveLastVersionLost).Select(r => r.Ref).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The kinds of action the proposal performs, for the review policy: those of its items (catalog edits,
    /// reactivations, archival and reassignment requests) and the loss of a video's last valid version.
    /// </summary>
    public IReadOnlyCollection<string> ActionKinds => ArchivedRefs.Count > 0
        ? [.. ReviewActionKinds.ForItems(NormalizedItems), ReviewActionKinds.LossOfLastValidVersion]
        : ReviewActionKinds.ForItems(NormalizedItems);

    /// <summary>A digest of the outcome, comparison, duplicates, and conflicts. A preview token is valid only while it stays the same.</summary>
    public string ComparisonDigest()
    {
        var json = JsonSerializer.Serialize(new
        {
            Outcome,
            Records,
            Duplicates = Duplicates.Select(d => d.ForAuthor()),
            Conflicts,
            Items = NormalizedItems.Select(Proposals.ItemToJson),
            // A profile publication invalidates every outdated preview.
            ProfileId,
            ProfileRevision,
        }, JsonOptions);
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
            throw RecordLockService.Locked(locked);
        }
        if (Conflicts.Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, "merge_conflicts",
                "The published catalog changed in ways that conflict with this proposal. Resolve each conflict, then preview again.")
            {
                Details = new Dictionary<string, object?> { ["conflicts"] = Conflicts },
            };
        }
        var hashes = Errors.Where(e => e.Code is ProposalEvaluator.HashConflict or HashModeration.HashGuard.Blocked or HashModeration.HashGuard.Reserved).ToList();
        if (hashes.Count > 0)
        {
            var code = hashes[0].Code;
            throw new HashModeration.ProposalHashConflictException(code, code switch
            {
                HashModeration.HashGuard.Blocked => "An OSHash of this proposal is blocked as a known collision. It cannot be assigned while the block is active.",
                HashModeration.HashGuard.Reserved => "An OSHash of this proposal is reserved for a file version of an archived video.",
                _ => "An OSHash of this proposal already belongs to another video. The published match stays unchanged.",
            }, [.. hashes.Where(h => h.ConflictAssociation is not null)])
            {
                Details = new Dictionary<string, object?> { ["refs"] = hashes.Select(h => h.Ref).Distinct().ToList() },
            };
        }
        if (Representation is { } representation && Errors.Any(e => Catalog.PublishedRepresentationCheck.IsRepresentationCode(e.Code)))
        {
            throw representation.ToException();
        }
        var validation = MetashareException.Validation([.. Errors.Select(e => new FieldError(
            e.Ref is null ? e.Field ?? "items" : e.Field is null ? e.Ref : $"{e.Ref}.{e.Field}", e.Code, e.Message, e.Ref))]);
        var archived = Errors.Where(e => e.Target is not null).Select(e => new { e.Ref, e.Field, e.Target }).ToList();
        // The archived records behind archived_reference errors, so a client can offer reactivation without a preview.
        throw archived.Count == 0 ? validation : new MetashareException(validation.Kind, validation.Code, validation.Message, validation.Fields)
        {
            Details = new Dictionary<string, object?> { ["archivedReferences"] = archived },
        };
    }
}

/// <summary>
/// Evaluates proposals with the same rules for preview, submission, revision, direct publication, and approval. It
/// reads the current published state; callers that publish run it inside their transaction after locking the
/// affected rows. Edited records whose base revision is outdated are merged with the latest published record:
/// independent catalog changes carry over and the remaining conflicts block the proposal until the author resolves
/// them. The final set of records is validated together: fields, references, unique names, file versions, and
/// potential duplicates, and every problem is reported per record and field.
/// </summary>
public sealed class ProposalEvaluator(
    MetashareDbContext db,
    ProfileStore profiles,
    ExternalIdClaimService claims,
    TimeProvider clock,
    Archive.RequestEvaluator requests,
    ArtworkReferences artwork,
    Merges.RecordRedirects redirects,
    ContentReports.ContentRestrictions restrictions,
    Catalog.PublishedRepresentationCheck representationCheck)
{
    public const string ProfileContextChanged = "profile_context_changed";
    public const string NotArchived = "record_not_archived";
    public const string ArchiveExpired = "archive_expired";
    public const string OshashRequired = "oshash_required";

    public const string RecordLocked = "record_locked";
    public const string BaseRevisionOutdated = "base_revision_outdated";
    public const string MergeConflict = "merge_conflict";
    public const string HashConflict = "hash_conflict";
    public const string ExplanationRequired = "explanation_required";
    public const string ReferenceMerged = "reference_merged";
    public const string RecordMerged = "record_merged";

    /// <summary>The proposal would bring back content a reviewer hid (vision: community content reports).</summary>
    public const string ContentRestricted = "content_restricted";

    /// <summary>Whether confirming a proposal publishes it now or submits it for review.</summary>
    public static string OutcomeFor(Actor actor, ShareSettingsSnapshot settings) =>
        actor.Can(Permission.PublishOwnEditsDirectly) && settings.Get(ShareSettings.DirectPublicationForTrustedRoles)
            ? ProposalOutcomes.PublishNow
            : ProposalOutcomes.SubmitForReview;

    /// <summary>
    /// Merges every edited record whose base revision is outdated with the latest published record. The base is the
    /// draft's comparison data, else the stored revision, else unavailable (every differing value needs a decision).
    /// Version corrections merge with the published versions whatever the revision, because confirmations and report
    /// decisions change versions without a new revision of the video.
    /// </summary>
    public async Task<IReadOnlyList<CatalogMerge>> MergeWithCatalogAsync(
        IReadOnlyList<ProposalItem> items, IReadOnlyDictionary<string, DraftBase>? bases, IReadOnlyList<MergeResolution>? resolutions, CancellationToken cancellationToken)
    {
        var edits = items.Where(i => i.Action.LocksRecord()).ToList();
        var ids = edits.Select(i => i.Ref).ToArray();
        var current = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        var versions = await VersionValuesAsync(edits.Where(i => i.VersionCorrections is { Count: > 0 }).Select(i => i.Ref).ToArray(), cancellationToken);
        var result = new List<CatalogMerge>();
        var restricted = await restrictions.CurrentAsync(cancellationToken);
        foreach (var item in edits)
        {
            var expectedState = item.Action == ProposalAction.Reactivate ? RecordStates.Archived : RecordStates.Published;
            if (!current.TryGetValue(item.Ref, out var record) || record.State != expectedState || record.Type != item.Type.ToWire()
                || item.BaseRevision is not { } baseRevision)
            {
                continue;
            }
            var conflicts = new List<MergeConflict>();
            var corrections = item.VersionCorrections;
            if (item.VersionCorrections is { Count: > 0 } raw)
            {
                corrections = MergeCorrections(item.Ref, raw, versions, resolutions, conflicts);
            }
            var correctionsChanged = !JsonNode.DeepEquals(corrections, item.VersionCorrections);
            if (baseRevision == record.Revision)
            {
                if (correctionsChanged || conflicts.Count > 0)
                {
                    result.Add(new CatalogMerge(item.Ref, baseRevision, record.Revision, item.Document, conflicts, corrections));
                }
                continue;
            }
            MergeBase mergeBase;
            if (bases is not null && bases.TryGetValue(item.Ref, out var tracked) && tracked.Revision == baseRevision)
            {
                mergeBase = MergeBase.Partial(tracked.Fields);
            }
            else
            {
                var stored = await db.Set<RecordRevisionEntity>().AsNoTracking()
                    .Where(r => r.RecordId == item.Ref && r.Revision == baseRevision)
                    .Select(r => r.Document).SingleOrDefaultAsync(cancellationToken);
                mergeBase = stored is null ? MergeBase.Unavailable : MergeBase.Full(JsonNode.Parse(stored)!.AsObject());
            }
            // Hidden content the author could not see stays, and no conflict shows it (vision: community content reports).
            var currentDocument = JsonNode.Parse(record.Document)!.AsObject();
            var restrictionsOfRecord = restricted.For(item.Ref);
            var proposed = restricted.IsEmpty ? item.Document : RestrictedContent.Preserve(item.Type, item.Document, currentDocument, restrictionsOfRecord, restricted.IsWithheld);
            var outcome = RecordMerge.Merge(item.Type, item.Ref, mergeBase, proposed, currentDocument, resolutions);
            result.Add(new CatalogMerge(item.Ref, baseRevision, record.Revision, outcome.Merged,
                [.. outcome.Conflicts.Select(c => RestrictedContent.Redact(item.Type, c, restrictionsOfRecord)), .. conflicts], corrections));
        }
        return result;
    }

    /// <summary>
    /// Merges each valid correction with its published version (<see cref="VersionCorrections.Merge"/>). A correction
    /// that is invalid or names a version the video never had stays as written, for the validation to report.
    /// Returns the rebased corrections, or null when none remains.
    /// </summary>
    private static JsonArray? MergeCorrections(
        string reference, JsonArray raw, IReadOnlyDictionary<(string VideoId, string VersionId), (bool Published, VersionValues Values)> versions,
        IReadOnlyList<MergeResolution>? resolutions, List<MergeConflict> conflicts)
    {
        var merged = new JsonArray();
        foreach (var node in raw)
        {
            var correction = VersionCorrections.TryParse(node);
            if (correction is null || !versions.TryGetValue((reference, correction.VersionId), out var version))
            {
                merged.Add(node?.DeepClone());
                continue;
            }
            var outcome = VersionCorrections.Merge(reference, correction, version.Published ? version.Values : null, resolutions);
            conflicts.AddRange(outcome.Conflicts);
            if (outcome.Correction is { } kept)
            {
                merged.Add(kept.ToJson());
            }
        }
        return merged.Count == 0 ? null : merged;
    }

    /// <summary>
    /// Every version the videos ever had, with whether it is still a published (valid) version and its current values.
    /// </summary>
    public async Task<IReadOnlyDictionary<(string VideoId, string VersionId), (bool Published, VersionValues Values)>> VersionValuesAsync(
        IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        if (videoIds.Count == 0)
        {
            return new Dictionary<(string, string), (bool, VersionValues)>();
        }
        var ids = videoIds.ToArray();
        var rows = await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => ids.Contains(v.VideoId)).ToListAsync(cancellationToken);
        return rows.ToDictionary(v => (v.VideoId, v.Id), v => (v.State == VersionStates.Published, ValuesOf(v)));
    }

    public static VersionValues ValuesOf(VideoVersionEntity version) =>
        new(version.Label, version.FileSize, version.Width, version.Height, version.DurationSeconds);

    /// <summary>
    /// Names of the published records a stored proposal links to, and of those its edited records linked to in the
    /// revision it was based on and link to now, so a comparison reads links (also removed ones) as names instead of
    /// IDs. Withheld records stay out.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, LinkedRecordView>> LinkedNamesAsync(
        IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        var edits = items.Where(i => i.Action.LocksRecord()).ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var editIds = edits.Keys.ToArray();
        var published = new List<(RecordType Type, string Document)>();
        if (editIds.Length > 0)
        {
            published.AddRange((await db.Set<RecordEntity>().AsNoTracking().Where(r => editIds.Contains(r.Id)).ToListAsync(cancellationToken))
                .Select(r => (edits[r.Id].Type, r.Document)));
            var baseRevisions = edits.Values.Where(i => i.BaseRevision is not null).Select(i => i.BaseRevision!.Value).Distinct().ToArray();
            published.AddRange((await db.Set<RecordRevisionEntity>().AsNoTracking()
                    .Where(r => editIds.Contains(r.RecordId) && baseRevisions.Contains(r.Revision) && r.Document != null)
                    .ToListAsync(cancellationToken))
                .Where(r => edits[r.RecordId].BaseRevision == r.Revision)
                .Select(r => (edits[r.RecordId].Type, r.Document!)));
        }
        var targets = ReferenceRules.Targets(items.Select(i => new ReferencedItem(i.Ref, i.Type, i.Action, i.Document)))
            .Concat(published.SelectMany(p => RecordLinks.Of(p.Type, RecordDocuments.Deserialize(p.Type, p.Document).ToJson()).Select(l => l.TargetId)))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (targets.Length == 0)
        {
            return new Dictionary<string, LinkedRecordView>(StringComparer.Ordinal);
        }
        var restricted = await restrictions.CurrentAsync(cancellationToken);
        var rows = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => targets.Contains(r.Id) && r.State == RecordStates.Published)
            .ToListAsync(cancellationToken);
        return rows.Where(r => !restricted.IsWithheld(r.Id)).ToDictionary(
            r => r.Id,
            r => new LinkedRecordView(r.Type, RecordDocuments.Deserialize(RecordTypes.Parse(r.Type), r.Document).Label),
            StringComparer.Ordinal);
    }

    public async Task<EvaluatedProposal> EvaluateAsync(
        IReadOnlyList<ProposalItem> input, string outcome, EvaluationOptions? options, CancellationToken cancellationToken)
    {
        options ??= new EvaluationOptions();
        if (input.Any(i => i.Action.IsStandaloneRequest()))
        {
            // Archival and reassignment requests stand alone and follow their own rules.
            return await requests.EvaluateAsync(input, outcome, options, cancellationToken);
        }
        var errors = new List<PreviewIssue>();
        var warnings = new List<PreviewIssue>();
        input = await FillReactivationsAsync(input, cancellationToken);

        // 0. Links to a record that was merged resolve to the survivor; the comparison shows each substitution.
        var (resolvedInput, merged) = await ResolveMergedReferencesAsync(input, warnings, cancellationToken);
        input = resolvedInput;

        // 0b. Hidden content the author could not see stays where it is. Read fresh: an approval rechecks restrictions
        //     inside its transaction after its row locks.
        var restricted = await restrictions.FreshAsync(cancellationToken);
        var restrictedCurrent = await RestrictedCurrentAsync(input, restricted, cancellationToken);
        input = [.. input.Select(i => i.Action.LocksRecord() && restrictedCurrent.TryGetValue(i.Ref, out var current)
            ? i with { Document = RestrictedContent.Preserve(i.Type, i.Document, current, restricted.For(i.Ref), restricted.IsWithheld) }
            : i)];

        // 1. Carry over intervening catalog changes into outdated edits.
        //    A resolution the merge cannot apply, such as a gallery choice outside the combined images, is the
        //    client's input error, reported on resolutions as the draft resolver and revisions do.
        Dictionary<string, CatalogMerge> merges;
        try
        {
            merges = (await MergeWithCatalogAsync(input, options.Bases, options.Resolutions, cancellationToken))
                .ToDictionary(m => m.Ref, StringComparer.Ordinal);
        }
        catch (MergeCorrectionException ex)
        {
            throw MetashareException.Validation([new FieldError("resolutions", ex.Code, ex.Message)]);
        }
        var conflicts = merges.Values.SelectMany(m => m.Conflicts).ToList();
        foreach (var conflict in conflicts)
        {
            errors.Add(new PreviewIssue(MergeConflict, conflict.Kind switch
            {
                MergeConflictKind.BaseUnavailable => "The version this edit started from is no longer available. Choose the value to keep.",
                MergeConflictKind.Limit => $"Together with the images added to the published record meanwhile, the gallery would hold {(conflict.Draft as JsonArray)?.Count} images, more than {CatalogLimits.MaxImagesPerVideo}. Choose the images to keep.",
                _ => "This value was also changed in the published catalog. Choose the value to keep.",
            }, conflict.Ref, conflict.Field));
        }
        var items = input.Select(i => merges.TryGetValue(i.Ref, out var m)
            ? i with { Document = m.Merged, BaseRevision = m.CurrentRevision, VersionCorrections = m.Corrections }
            : i).ToList();

        // 2. Validate every document on its own against the active profile. An edit sees the published document, so a
        //    deprecated code the record already holds may stay. Values written under another profile ID are never
        //    reinterpreted: they are reported for explicit correction and left out of the validation.
        var rules = await profiles.GetRulesAsync(cancellationToken);
        var profile = rules.Profile;
        var editRefs = items.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).ToArray();
        var published = (await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => editRefs.Contains(r.Id) && r.State == RecordStates.Published)
                .Select(r => new { r.Id, r.Type, r.Document }).ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id, r => (r.Type, Json: JsonNode.Parse(r.Document)!.AsObject()), StringComparer.Ordinal);
        var validated = new Dictionary<string, ValidatedDocument>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var current = published.TryGetValue(item.Ref, out var row) && row.Type == item.Type.ToWire() ? row.Json : null;
            var document = item.Document;
            if (options.ProfileContext is { } context && context != profile.Id)
            {
                document = (JsonObject)document.DeepClone();
                foreach (var field in RecordFields.ProfileDependent(item.Type).Where(f => document[f.Name] is not null).ToList())
                {
                    errors.Add(new PreviewIssue(ProfileContextChanged,
                        "This value was entered under another metadata profile. Remove it or enter it again for the current profile.", item.Ref, field.Name));
                    document.Remove(field.Name);
                }
            }
            var result = RecordValidator.Validate(item.Type, document, new ValidationContext(profile.Definition, current));
            validated[item.Ref] = result;
            errors.AddRange(result.Errors.Select(e => new PreviewIssue(e.Code, e.Message, item.Ref, e.Field)));
            warnings.AddRange(result.Warnings.Select(w => new PreviewIssue(w.Code, w.Message, item.Ref, w.Field)));
            if (item.Explanation is { } explanation && Metashare.Core.Accounts.AccountRules.CountCharacters(explanation.Trim()) > CatalogLimits.ExplanationMaxLength)
            {
                errors.Add(new PreviewIssue("length", $"Use at most {CatalogLimits.ExplanationMaxLength:N0} characters for the explanation.", item.Ref, "explanation"));
            }

            // The share's minimum requirements: complete for a new record and for a reactivated one, which must meet the
            // requirements in force now (vision: reactivation requires all current minimum fields and relationships);
            // for an edit, met requirements stay met.
            var proposed = result.Document.ToJson();
            if (item.Action is ProposalAction.Create or ProposalAction.Reactivate)
            {
                var message = item.Action == ProposalAction.Reactivate ? "The share now requires this field. Add it to reactivate the record." : null;
                errors.AddRange(rules.Requirements.Missing(item.Type, proposed).Select(m => new PreviewIssue(m.Code, message ?? m.Message, item.Ref, m.Field)));
            }
            else if (current is not null)
            {
                var (cleared, unmet) = rules.Requirements.CheckEdit(item.Type, current, proposed);
                errors.AddRange(cleared.Select(m => new PreviewIssue(m.Code, m.Message, item.Ref, m.Field)));
                warnings.AddRange(unmet.Select(m => new PreviewIssue(m.Code, m.Message, item.Ref, m.Field)));
            }
        }
        var normalized = items.Select(i => i with
        {
            Document = validated[i.Ref].Document.ToJson(),
            Explanation = string.IsNullOrWhiteSpace(i.Explanation) ? null : i.Explanation.Trim(),
        }).ToList();

        // 3. Load the edited records, link targets, and anything a temporary reference could collide with.
        // Edits and reactivations name existing records; both lock them.
        var editIds = normalized.Where(i => i.Action.LocksRecord()).Select(i => i.Ref).ToList();
        var archival = await requests.ArchivalStatesAsync(normalized.Where(i => i.Action == ProposalAction.Reactivate).Select(i => i.Ref).ToList(), cancellationToken);
        var now = clock.GetUtcNow();
        var referenced = ReferenceRules.Targets(normalized.Select(i => new ReferencedItem(i.Ref, i.Type, i.Action, i.Document)));
        var lookup = editIds.Concat(referenced).Concat(normalized.Where(i => i.Action == ProposalAction.Create).Select(i => i.Ref))
            .Distinct(StringComparer.Ordinal).ToArray();
        var known = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => lookup.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        var locks = await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => editIds.Contains(l.RecordId))
            .ToDictionaryAsync(l => l.RecordId, l => l.SubmissionId, StringComparer.Ordinal, cancellationToken);

        var records = new List<PreviewRecord>();
        var currentDocuments = new Dictionary<string, RecordDocument>(StringComparer.Ordinal);
        foreach (var item in normalized)
        {
            RecordDocument? before = null;
            if (item.Action == ProposalAction.Create && known.ContainsKey(item.Ref))
            {
                errors.Add(new PreviewIssue("ref_taken", "This temporary reference is the ID of an existing record. Choose another reference.", item.Ref, "ref"));
            }
            if (item.Action == ProposalAction.Edit)
            {
                if (merged.TryGetValue(item.Ref, out var survivor))
                {
                    errors.Add(new PreviewIssue(RecordMerged, $"This record was merged into {survivor}. Edit {survivor} instead.", item.Ref));
                }
                else if (!known.TryGetValue(item.Ref, out var record) || record.State != RecordStates.Published || record.Type != item.Type.ToWire())
                {
                    errors.Add(new PreviewIssue("record_not_found", "This record does not exist or is not published.", item.Ref));
                }
                else
                {
                    before = RecordDocuments.Deserialize(item.Type, record.Document);
                    currentDocuments[item.Ref] = before;
                    if (record.Revision != item.BaseRevision && !await RepointedByMergeOnlyAsync(item.Ref, item.BaseRevision, record.Revision, locks, options.Submission, cancellationToken))
                    {
                        errors.Add(new PreviewIssue(BaseRevisionOutdated,
                            "This record changed after the proposal started. Compare it with the latest published record.", item.Ref));
                    }
                    if (locks.TryGetValue(item.Ref, out var owner) && owner != options.Submission)
                    {
                        errors.Add(new PreviewIssue(RecordLocked,
                            "Another open submission is changing this record. It can be edited again after that submission is decided.", item.Ref));
                    }
                }
            }
            if (item.Action == ProposalAction.Reactivate)
            {
                if (!known.TryGetValue(item.Ref, out var record) || record.Type != item.Type.ToWire() || record.State != RecordStates.Archived)
                {
                    errors.Add(record is not null && record.State == RecordStates.Published && record.Type == item.Type.ToWire()
                        ? new PreviewIssue(NotArchived, "This record is published. Edit it instead of reactivating it.", item.Ref)
                        : new PreviewIssue("record_not_found", "This record does not exist in the archive.", item.Ref));
                }
                else
                {
                    before = RecordDocuments.Deserialize(item.Type, record.Document);
                    currentDocuments[item.Ref] = before;
                    if (record.Revision != item.BaseRevision && !await RepointedByMergeOnlyAsync(item.Ref, item.BaseRevision, record.Revision, locks, options.Submission, cancellationToken))
                    {
                        errors.Add(new PreviewIssue(BaseRevisionOutdated,
                            "This archived record changed after the proposal started. Compare it with the latest archived record.", item.Ref));
                    }
                    var heldBy = locks.TryGetValue(item.Ref, out var owner) ? owner : (Guid?)null;
                    if (heldBy is not null && heldBy != options.Submission)
                    {
                        errors.Add(new PreviewIssue(RecordLocked,
                            "Another open submission already reactivates this record. Try again after that submission is decided.", item.Ref));
                    }
                    else if (heldBy is null && archival.TryGetValue(item.Ref, out var state) && ArchiveRetention.IsExpired(state.RetainUntil, now))
                    {
                        // Expiry applies even before cleanup has run; an open request that already holds the record protects it.
                        errors.Add(new PreviewIssue(ArchiveExpired, "This archived record has passed its retention period and is about to be deleted. It can no longer be reactivated.", item.Ref));
                    }
                }
            }
            var document = validated[item.Ref].Document;
            // Comparisons never carry hidden content; authorized reviewers inspect it in the content review.
            var changes = RestrictedContent.Redact(item.Type, RecordComparison.Compare(before, document), restricted.For(item.Ref));
            if (item.Action.LocksRecord() && before is not null)
            {
                foreach (var field in RestrictedContent.Reintroduced(item.Type, document.ToJson(), before.ToJson(), restricted.For(item.Ref)))
                {
                    errors.Add(new PreviewIssue(ContentRestricted,
                        "This value was hidden after a content report. It cannot be published again; enter different content.", item.Ref, field));
                }
            }
            if (item.Action == ProposalAction.Edit && before is not null && changes.Count == 0 && item.Versions is not { Count: > 0 } && item.RemovedVersions is not { Count: > 0 }
                && item.VersionCorrections is not { Count: > 0 })
            {
                errors.Add(new PreviewIssue("no_changes", "This edit changes nothing. Change a field or remove the record from the proposal.", item.Ref));
            }
            records.Add(new PreviewRecord(
                item.Ref, item.Type.ToWire(), item.Action.ToWire(), item.Action.Label(), document.Label, changes));
        }

        // 4. References of the final set, checked together.
        var catalog = known.ToDictionary(p => p.Key, p => new KnownRecord(RecordTypes.Parse(p.Value.Type), p.Value.State), StringComparer.Ordinal);
        var referenceIssues = ReferenceRules.Check([.. normalized.Select(i => new ReferencedItem(i.Ref, i.Type, i.Action, i.Document))], catalog);
        var archivedTargets = await ArchivedTargetsAsync(normalized, referenceIssues, known, options.Submission, now, cancellationToken);
        // A link to a withheld record reads like a link to a record that does not exist, whatever its state, so no issue
        // names it or tells that it is archived (vision: community content reports).
        var linkTargets = restricted.IsEmpty
            ? []
            : normalized.SelectMany(i => RecordLinks.Of(i.Type, i.Document).Select(l => (Key: (i.Ref, l.Path), Link: l)))
                .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().Link);
        var reportedLinks = new HashSet<(string, string)>();
        foreach (var (reference, issue) in referenceIssues)
        {
            if (linkTargets.TryGetValue((reference, issue.Field ?? ""), out var withheldLink) && restricted.IsWithheld(withheldLink.TargetId))
            {
                var noun = withheldLink.TargetType.ToWire();
                errors.Add(new PreviewIssue(ReferenceRules.UnknownReference,
                    $"This {noun} does not exist. Choose a published {noun} or add it to this proposal.", reference, issue.Field));
                reportedLinks.Add((reference, issue.Field ?? ""));
                continue;
            }
            errors.Add(new PreviewIssue(issue.Code, issue.Message, reference, issue.Field,
                Target: issue.Code == ReferenceRules.ArchivedReference ? archivedTargets.GetValueOrDefault((reference, issue.Field ?? "")) : null));
        }
        // A record withheld after a content report cannot gain new links; links the record already had stay hidden.
        if (!restricted.IsEmpty)
        {
            foreach (var item in normalized)
            {
                var existing = item.Action.LocksRecord() && known.TryGetValue(item.Ref, out var current)
                    ? RecordLinks.Of(item.Type, JsonNode.Parse(current.Document)!.AsObject()).Select(l => l.TargetId).ToHashSet(StringComparer.Ordinal)
                    : [];
                foreach (var link in RecordLinks.Of(item.Type, item.Document).Where(l => restricted.IsWithheld(l.TargetId) && !existing.Contains(l.TargetId) && !reportedLinks.Contains((item.Ref, l.Path))))
                {
                    var noun = link.TargetType.ToWire();
                    errors.Add(new PreviewIssue(ReferenceRules.UnknownReference,
                        $"This {noun} does not exist. Choose a published {noun} or add it to this proposal.", item.Ref, link.Path));
                }
            }
        }
        var referencedItems = normalized.Select(i => new ReferencedItem(i.Ref, i.Type, i.Action, i.Document)).ToList();
        var involved = CategoryHierarchy.Involved(referencedItems).ToArray();
        if (involved.Length > 0)
        {
            var parentLinks = await db.Set<RecordLinkEntity>().AsNoTracking()
                .Where(l => l.Kind == "parent" && (involved.Contains(l.RecordId) || involved.Contains(l.TargetId)))
                .Select(l => new { l.RecordId, l.TargetId }).ToListAsync(cancellationToken);
            foreach (var (reference, issue) in CategoryHierarchy.Check(referencedItems, parentLinks.Select(l => (l.RecordId, l.TargetId))))
            {
                errors.Add(new PreviewIssue(issue.Code, issue.Message, reference, issue.Field));
            }
        }
        // The comparison shows the published side too, so a link the proposal removes needs its name as well.
        var publishedTargets = normalized.Where(i => currentDocuments.ContainsKey(i.Ref))
            .SelectMany(i => RecordLinks.Of(i.Type, currentDocuments[i.Ref].ToJson()).Select(l => l.TargetId))
            .ToHashSet(StringComparer.Ordinal);
        var removedOnly = publishedTargets.Where(id => !known.ContainsKey(id)).ToArray();
        var removedTargets = removedOnly.Length == 0
            ? new Dictionary<string, RecordEntity>(StringComparer.Ordinal)
            : await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => removedOnly.Contains(r.Id))
                .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        RecordEntity? Named(string id) =>
            known.TryGetValue(id, out var record) || removedTargets.TryGetValue(id, out record) ? record : null;
        var linked = referenced.Concat(publishedTargets).Distinct(StringComparer.Ordinal)
            .Select(id => (Id: id, Record: Named(id)))
            .Where(entry => entry.Record is { State: RecordStates.Published } && !restricted.IsWithheld(entry.Id))
            .ToDictionary(entry => entry.Id, entry => new LinkedRecordView(entry.Record!.Type, RecordDocuments.Deserialize(RecordTypes.Parse(entry.Record.Type), entry.Record.Document).Label), StringComparer.Ordinal);

        // 4b. Artwork: the images the author may reference, and no image changes while artwork is switched off.
        var author = await ArtworkEvaluation.AuthorOfAsync(db, options.AuthorId, options.Submission, cancellationToken);
        foreach (var issue in await artwork.CheckAsync([.. normalized.Select(i => ArtworkEvaluation.ItemOf(i, known))], author, enforceSetting: true, cancellationToken, options.MergeRewrite))
        {
            errors.Add(new PreviewIssue(issue.Code, issue.Message, issue.Ref, issue.Field));
        }

        // 5. Unique names: within the proposal and against published records.
        await CheckUniqueNamesAsync(normalized, validated, editIds, errors, cancellationToken);

        // 6. File versions: hash rules and the first published match.
        var (versionViews, archived) = await CheckVersionsAsync(normalized, errors, conflicts, cancellationToken);
        records = [.. records.Select(r => versionViews.TryGetValue(r.Ref, out var v)
            ? r with { Versions = v, Consequence = archived.Contains(r.Ref) ? ProposalConsequences.ArchiveLastVersionLost : null }
            : r)];
        // A video archived after losing its last valid version returns only with a new valid, unblocked OSHash.
        foreach (var item in normalized.Where(i => i.Action == ProposalAction.Reactivate && archival.TryGetValue(i.Ref, out var state) && state.RequiresOshash))
        {
            if (!(versionViews.TryGetValue(item.Ref, out var views) && views.Any(v => v.Status == "new")))
            {
                errors.Add(new PreviewIssue(OshashRequired,
                    "This video was archived after losing its last valid file version. Add a file version with a new valid OSHash to reactivate it.", item.Ref, "versions"));
            }
        }

        // 7. External IDs: one record per type, system, and ID across the proposal, published and archived records, and
        //    other open submissions.
        errors.AddRange(await claims.CheckAsync(
            [.. normalized.Where(i => validated[i.Ref].IsValid).Select(i => new ClaimCandidate(i.Ref, i.Type, i.Action, i.Document,
                published.TryGetValue(i.Ref, out var p) && p.Type == i.Type.ToWire() ? p.Json : null))],
            profile.Definition, options.Submission, cancellationToken));

        // 8. Potential duplicates against published and archived records and other pending submissions.
        var duplicates = await FindDuplicatesAsync(normalized, validated, currentDocuments, options.Submission, options.SkipPendingDuplicates, restricted, cancellationToken);
        // An exact unique conflict already blocks the record; asking for an explanation as well would only add noise.
        var nameTaken = errors.Where(e => e.Code == "name_taken").Select(e => e.Ref).ToHashSet(StringComparer.Ordinal);
        foreach (var flag in duplicates.Where(f => f.ExplanationRequired && f.Explanation is null && !nameTaken.Contains(f.Ref) && !options.MergeRewrite))
        {
            errors.Add(new PreviewIssue(ExplanationRequired, flag.Matches.Any(m => m.Kind == DuplicateKinds.Published)
                ? "A published record looks like this one. Link to it, edit it instead, or explain why this record is distinct."
                : "An archived record looks like this one. Request its reactivation instead, or explain why this record is distinct.", flag.Ref, "explanation"));
        }

        // 9. Optional improvements, such as a first OSHash or a cover, kept apart from the share's requirements.
        var improvements = await ImprovementsAsync(normalized, versionViews, rules, cancellationToken);

        // 10. The published representation: once nothing else stands in the way, the documents the proposal would
        //     publish are checked against pacanido's schema and size limits with the code publication runs again before
        //     it commits, so the author learns of a refusal at preview and submission, not when a reviewer approves.
        Catalog.RepresentationProblem? representation = null;
        if (errors.Count == 0 && !options.RepresentationCheckedAfterWrite)
        {
            representation = await CheckRepresentationAsync(normalized, currentDocuments, versionViews, cancellationToken);
            if (representation is { } problem)
            {
                // A video outside the proposal that a grown linked record reaches is named by its ID, so the author can open it.
                var outsideVideo = problem.Ref is null && (problem.Details.GetValueOrDefault("type") as string ?? "video") == "video";
                errors.Add(new PreviewIssue(problem.Code, problem.Message, problem.Ref, problem.Field, RecordId: outsideVideo ? problem.RecordId : null));
            }
        }

        // Comparisons never show links to withheld records or hidden image uses either.
        var redactor = await ContentReports.Redactor.LoadAsync(db, restricted, [], records, cancellationToken);
        records = [.. records.Select(redactor.Record)];
        return new EvaluatedProposal(outcome, records, warnings, errors, normalized, conflicts, duplicates, linked, profile.Id, profile.PublisherRevision, improvements)
        {
            Representation = representation,
        };
    }

    /// <summary>
    /// Builds the state the proposal would publish, with placeholder IDs for the records it creates and the file versions
    /// its videos would carry, and checks it (see <see cref="Catalog.PublishedRepresentationCheck"/>).
    /// </summary>
    private async Task<Catalog.RepresentationProblem?> CheckRepresentationAsync(
        IReadOnlyList<ProposalItem> items, IReadOnlyDictionary<string, RecordDocument> currentDocuments,
        IReadOnlyDictionary<string, IReadOnlyList<ProposedVersionView>> versionViews, CancellationToken cancellationToken)
    {
        var written = items.Where(i => i.Action.WritesDocument()).ToList();
        if (written.Count == 0)
        {
            return null;
        }
        // A placeholder has the length of a real ID, so the measured document has the size it will have.
        var created = 0;
        var ids = written.ToDictionary(i => i.Ref, i => i.Action == ProposalAction.Create ? $"preview{created++:D9}" : i.Ref, StringComparer.Ordinal);
        var refById = ids.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
        var records = written.Select(i => new Catalog.RepresentedRecord(ids[i.Ref],
            RecordDocuments.FromJson(i.Type, RecordLinks.Rewrite(i.Type, i.Document, ids)),
            i.Action == ProposalAction.Create ? null : currentDocuments.GetValueOrDefault(i.Ref))).ToList();

        var videos = written.Where(i => i.Type == RecordType.Video).ToList();
        var stored = await representationCheck.StoredVersionsAsync([.. videos.Where(i => i.Action.LocksRecord()).Select(i => i.Ref)], cancellationToken);
        var versions = new Dictionary<string, IReadOnlyList<PublishedVersion>>(StringComparer.Ordinal);
        var added = 0;
        foreach (var video in videos)
        {
            var list = stored[video.Ref].ToList();
            foreach (var view in versionViews.GetValueOrDefault(video.Ref) ?? [])
            {
                switch (view.Status)
                {
                    case ProposedVersionStatuses.Remove:
                        list.RemoveAll(v => v.Id == view.VersionId);
                        break;
                    case ProposedVersionStatuses.Correct:
                        list = [.. list.Select(v => v.Id == view.VersionId ? v with { Label = view.Label } : v)];
                        break;
                    case ProposedVersionStatuses.New:
                        list.Add(new PublishedVersion($"previewv{added++:D8}", view.Oshash, view.Label));
                        break;
                    default:
                        break;
                }
            }
            versions[ids[video.Ref]] = list;
        }
        var state = new Catalog.ProposedState(records.ToDictionary(r => r.RecordId, r => r.Document, StringComparer.Ordinal), versions);
        return await representationCheck.CheckAsync(records, refById, state, cancellationToken);
    }

    /// <summary>The optional improvements of every record the proposal writes (see <see cref="QualityHints"/>).</summary>
    private async Task<IReadOnlyList<PreviewIssue>> ImprovementsAsync(
        IReadOnlyList<ProposalItem> items, IReadOnlyDictionary<string, IReadOnlyList<ProposedVersionView>> versionViews, CatalogRules rules,
        CancellationToken cancellationToken)
    {
        var written = items.Where(i => i.Action.WritesDocument()).ToList();
        var existingVideos = written.Where(i => i.Type == RecordType.Video && i.Action.LocksRecord()).Select(i => i.Ref).ToArray();
        var live = existingVideos.Length == 0
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : await db.Set<VideoVersionEntity>().AsNoTracking()
                .Where(v => existingVideos.Contains(v.VideoId) && v.State == VersionStates.Published)
                .GroupBy(v => v.VideoId).ToDictionaryAsync(g => g.Key, g => g.Count(), StringComparer.Ordinal, cancellationToken);
        var result = new List<PreviewIssue>();
        foreach (var item in written)
        {
            var views = versionViews.GetValueOrDefault(item.Ref) ?? [];
            var versions = live.GetValueOrDefault(item.Ref)
                - views.Count(v => v.Status == ProposedVersionStatuses.Remove)
                + views.Count(v => v.Status == ProposedVersionStatuses.New);
            result.AddRange(QualityHints.For(item.Type, item.Document, versions > 0, rules.ArtworkEnabled, rules.Requirements.For(item.Type))
                .Select(h => new PreviewIssue(h.Code, h.Message, item.Ref, h.Field)));
        }
        return result;
    }

    /// <summary>The current documents of edited and reactivated records that have hidden content.</summary>
    private async Task<Dictionary<string, JsonObject>> RestrictedCurrentAsync(
        IReadOnlyList<ProposalItem> items, ContentReports.RestrictionSnapshot restricted, CancellationToken cancellationToken)
    {
        if (restricted.IsEmpty)
        {
            return new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        }
        var ids = items.Where(i => i.Action.LocksRecord()).Select(i => i.Ref).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        }
        return (await db.Set<RecordEntity>().AsNoTracking()
                .Where(r => ids.Contains(r.Id) && (r.State == RecordStates.Published || r.State == RecordStates.Archived))
                .Select(r => new { r.Id, r.Document }).ToListAsync(cancellationToken))
            .ToDictionary(r => r.Id, r => JsonNode.Parse(r.Document)!.AsObject(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The archived record behind each <c>archived_reference</c>, keyed by the linking item and field path: its name, and
    /// whether a reactivation can be requested for it now (not while another submission reactivates it, and not after
    /// its retention passed).
    /// </summary>
    private async Task<Dictionary<(string Ref, string Field), ArchivedReferenceTarget>> ArchivedTargetsAsync(
        IReadOnlyList<ProposalItem> items, IReadOnlyList<(string Ref, DocumentIssue Issue)> issues, IReadOnlyDictionary<string, RecordEntity> known,
        Guid? submission, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(string, string), ArchivedReferenceTarget>();
        var archived = issues.Where(i => i.Issue.Code == ReferenceRules.ArchivedReference).ToList();
        if (archived.Count == 0)
        {
            return result;
        }
        var byRef = items.ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var targets = archived.Select(i => (i.Ref, Field: i.Issue.Field ?? "", Target: RecordLinks.Of(byRef[i.Ref].Type, byRef[i.Ref].Document)
            .FirstOrDefault(l => l.Path == i.Issue.Field)?.TargetId)).Where(t => t.Target is not null).ToList();
        var ids = targets.Select(t => t.Target!).Distinct(StringComparer.Ordinal).ToArray();
        var states = await requests.ArchivalStatesAsync(ids, cancellationToken);
        var reactivating = await db.Set<RecordLockEntity>().AsNoTracking().Where(l => ids.Contains(l.RecordId))
            .ToDictionaryAsync(l => l.RecordId, l => l.SubmissionId, StringComparer.Ordinal, cancellationToken);
        foreach (var (reference, field, target) in targets)
        {
            if (!known.TryGetValue(target!, out var record))
            {
                continue;
            }
            var type = RecordTypes.Parse(record.Type);
            var state = states.GetValueOrDefault(record.Id);
            var unavailable = reactivating.TryGetValue(record.Id, out var holder) && holder != submission ? "reactivation_open"
                : state is not null && ArchiveRetention.IsExpired(state.RetainUntil, now) ? ArchiveExpired
                : null;
            result[(reference, field)] = new ArchivedReferenceTarget(record.Id, record.Type, RecordDocuments.Deserialize(type, record.Document).Label,
                unavailable is null, unavailable);
        }
        return result;
    }

    /// <summary>
    /// Rewrites every link to a retired record to the record it was merged into, without repeating a link the item
    /// already has, and reports each substitution as a warning. Also returns the survivors of retired records that an
    /// item edits, which can no longer be edited themselves.
    /// </summary>
    private async Task<(IReadOnlyList<ProposalItem> Items, IReadOnlyDictionary<string, string> Merged)> ResolveMergedReferencesAsync(
        IReadOnlyList<ProposalItem> items, List<PreviewIssue> warnings, CancellationToken cancellationToken)
    {
        var created = items.Where(i => i.Action == ProposalAction.Create).Select(i => i.Ref).ToHashSet(StringComparer.Ordinal);
        var candidates = items.SelectMany(i => RecordLinks.Of(i.Type, i.Document)).Select(l => l.TargetId)
            .Concat(items.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref))
            .Where(id => !created.Contains(id))
            .ToHashSet(StringComparer.Ordinal);
        var map = await redirects.ResolveAsync(candidates, cancellationToken);
        if (map.Count == 0)
        {
            return (items, map);
        }
        var result = new List<ProposalItem>();
        foreach (var item in items)
        {
            var links = RecordLinks.Of(item.Type, item.Document).Where(l => map.ContainsKey(l.TargetId)).ToList();
            if (links.Count == 0)
            {
                result.Add(item);
                continue;
            }
            foreach (var link in links)
            {
                var survivor = map[link.TargetId];
                warnings.Add(new PreviewIssue(ReferenceMerged,
                    $"The linked record {link.TargetId} was merged into {survivor}. The link now points to {survivor}.", item.Ref, link.Path));
            }
            result.Add(item with { Document = RecordLinks.Deduplicate(item.Type, RecordLinks.Rewrite(item.Type, item.Document, map)) });
        }
        return (result, map);
    }

    /// <summary>
    /// Whether every revision after the submission's base revision is a merge revision that only repointed the record's
    /// links to a surviving record (decision record 0020, proposed decision 4). That holds for a record whose lock this
    /// submission holds throughout: nothing but a merge can change a locked record, and a merge never touches the
    /// locked record's own fields. The submission's links to the retired record are rewritten to the survivor like the
    /// merge did, so its proposed document still applies in full; it is neither outdated nor conflicting.
    /// </summary>
    private async Task<bool> RepointedByMergeOnlyAsync(
        string recordId, int? baseRevision, int currentRevision, IReadOnlyDictionary<string, Guid> locks, Guid? submission, CancellationToken cancellationToken)
    {
        if (submission is null || baseRevision is null || baseRevision >= currentRevision || !locks.TryGetValue(recordId, out var owner) || owner != submission)
        {
            return false;
        }
        var kinds = await db.Set<RecordRevisionEntity>().AsNoTracking()
            .Where(r => r.RecordId == recordId && r.Revision > baseRevision && r.Revision <= currentRevision)
            .Select(r => r.Kind).ToListAsync(cancellationToken);
        return kinds.Count == currentRevision - baseRevision.Value && kinds.All(k => k == RevisionKinds.Merge);
    }

    private async Task CheckUniqueNamesAsync(
        List<ProposalItem> items, Dictionary<string, ValidatedDocument> validated, List<string> editIds, List<PreviewIssue> errors, CancellationToken cancellationToken)
    {
        var names = new List<(ProposalItem Item, string Scope, string Key)>();
        foreach (var item in items)
        {
            var document = validated[item.Ref].Document;
            if (validated[item.Ref].IsValid && UniqueNames.ScopeFor(document) is { } scope)
            {
                names.Add((item, scope, UniqueNames.KeyFor(document)));
            }
        }
        foreach (var group in names.GroupBy(n => (n.Scope, n.Key)).Where(g => g.Count() > 1))
        {
            foreach (var (item, _, _) in group.Skip(1))
            {
                errors.Add(new PreviewIssue("name_taken", "Another record in this proposal already uses this name.", item.Ref, item.Type.PrimaryField()));
            }
        }
        if (names.Count == 0)
        {
            return;
        }
        var scopes = names.Select(n => n.Scope).Distinct().ToArray();
        var keys = names.Select(n => n.Key).Distinct().ToArray();
        var taken = await db.Set<RecordNameEntity>().AsNoTracking()
            .Where(n => n.UniqueScope != null && scopes.Contains(n.UniqueScope) && keys.Contains(n.UniqueKey!) && !editIds.Contains(n.RecordId))
            .Join(db.Set<RecordEntity>(), n => n.RecordId, r => r.Id, (n, r) => new { n.UniqueScope, n.UniqueKey, r.State })
            .ToListAsync(cancellationToken);
        foreach (var (item, scope, key) in names)
        {
            var holder = taken.FirstOrDefault(t => t.UniqueScope == scope && t.UniqueKey == key);
            if (holder?.State == RecordStates.Archived)
            {
                // Archived records keep their names, so they can return under their original ID.
                errors.Add(new PreviewIssue("name_taken",
                    "An archived record of this type uses this name. Request its reactivation instead of creating a new record.", item.Ref, item.Type.PrimaryField()));
            }
            else if (holder is not null)
            {
                errors.Add(new PreviewIssue("name_taken", item.Type == RecordType.Category
                    ? "A published category with the same parent already uses this name. Category names are unique among siblings regardless of case."
                    : "A published record of this type already uses this name. Names are unique regardless of case.", item.Ref, item.Type.PrimaryField()));
            }
        }
    }

    /// <summary>
    /// Checks new, deleted, and corrected file versions: hash rules, duplicates within the proposal, the first published
    /// match, blocks, reservations for archived videos, deleted and corrected versions that must be published versions
    /// of the edited video, the values of corrections, and the limit of versions per video after the whole operation.
    /// Returns the version views per record and the edited videos that would lose their last valid version (a valid
    /// replacement in the same proposal keeps a video published, and a video that never had a version stays
    /// published). A correction of a version that was removed meanwhile is already a merge conflict.
    /// </summary>
    private async Task<(Dictionary<string, IReadOnlyList<ProposedVersionView>> Views, IReadOnlySet<string> Archived)> CheckVersionsAsync(
        List<ProposalItem> items, List<PreviewIssue> errors, IReadOnlyList<MergeConflict> conflicts, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, IReadOnlyList<ProposedVersionView>>(StringComparer.Ordinal);
        var archived = new HashSet<string>(StringComparer.Ordinal);
        var parsed = new List<(ProposalItem Item, int Index, ProposedVersion Version)>();
        foreach (var item in items.Where(i => i.Versions is { Count: > 0 }))
        {
            for (var i = 0; i < item.Versions!.Count; i++)
            {
                var (version, issues) = VersionRules.Validate(item.Versions[i] as JsonObject ?? []);
                errors.AddRange(issues.Select(issue => new PreviewIssue(issue.Code, issue.Message, item.Ref, $"versions[{i}].{issue.Field}")));
                if (issues.Count == 0)
                {
                    parsed.Add((item, i, version));
                }
            }
        }
        foreach (var group in parsed.GroupBy(p => p.Version.Oshash, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            foreach (var (item, index, _) in group.Skip(1))
            {
                errors.Add(new PreviewIssue("duplicate_hash", "This OSHash appears more than once in the proposal. A file belongs to one version.", item.Ref, $"versions[{index}].oshash"));
            }
        }
        static bool ChangesPublished(ProposalItem i) => i.RemovedVersions is { Count: > 0 } || i.VersionCorrections is { Count: > 0 };
        var removing = items.Where(i => i.Action == ProposalAction.Edit && i.Type == RecordType.Video && ChangesPublished(i)).ToList();
        if (parsed.Count == 0 && removing.Count == 0)
        {
            return (result, archived);
        }

        var hashes = parsed.Select(p => p.Version.Oshash).Distinct().ToArray();
        var live = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => a.Algorithm == OsHash.Algorithm && hashes.Contains(a.Hash) && a.State == AssociationStates.Live)
            .ToDictionaryAsync(a => a.Hash, a => (a.VideoId, a.VersionId, Association: a.Id), StringComparer.Ordinal, cancellationToken);
        var ownerIds = live.Values.Select(v => v.VideoId).Distinct().ToArray();
        var archivedOwners = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => ownerIds.Contains(r.Id) && r.State == RecordStates.Archived).Select(r => r.Id).ToListAsync(cancellationToken);
        var blocked = await db.Set<HashModeration.HashBlockEntity>().AsNoTracking()
            .Where(b => b.Algorithm == OsHash.Algorithm && b.LiftedAt == null && hashes.Contains(b.Hash))
            .Select(b => b.Hash).ToListAsync(cancellationToken);
        var videoIds = items.Where(i => i.Action.LocksRecord() && (i.Versions is { Count: > 0 } || ChangesPublished(i)))
            .Select(i => i.Ref).ToArray();
        // Published versions of the edited videos with their live hashes. They are the valid versions of each video.
        var published = await db.Set<VideoVersionEntity>().AsNoTracking()
            .Where(v => videoIds.Contains(v.VideoId) && v.State == VersionStates.Published)
            .Join(db.Set<HashAssociationEntity>().Where(a => a.State == AssociationStates.Live),
                v => new { v.VideoId, VersionId = v.Id }, a => new { a.VideoId, a.VersionId }, (v, a) => new { v, a.Hash })
            .ToListAsync(cancellationToken);
        var publishedByVideo = published.GroupBy(p => p.v.VideoId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToDictionary(p => p.v.Id, p => (p.v, p.Hash), StringComparer.Ordinal), StringComparer.Ordinal);

        var removedMeanwhile = conflicts.Where(c => c.Field == VersionCorrections.Member && c.Kind == MergeConflictKind.RemovedAndChanged)
            .Select(c => (c.Ref, Item: c.Item ?? "")).ToHashSet();
        foreach (var item in items.Where(i => (i.Versions is { Count: > 0 } || ChangesPublished(i)) && i.Type == RecordType.Video))
        {
            var views = new List<ProposedVersionView>();
            var current = publishedByVideo.GetValueOrDefault(item.Ref) ?? [];
            var removedIds = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < (item.RemovedVersions?.Count ?? 0); i++)
            {
                var id = item.RemovedVersions![i]!.GetValue<string>();
                if (item.Action != ProposalAction.Edit || !current.TryGetValue(id, out var existing))
                {
                    errors.Add(new PreviewIssue("version_not_found", "This file version is not a published version of the video.", item.Ref, $"removedVersions[{i}]"));
                    continue;
                }
                removedIds.Add(id);
                views.Add(new ProposedVersionView(existing.Hash, existing.v.Label, existing.v.FileSize, existing.v.Width, existing.v.Height, existing.v.DurationSeconds, "remove", id));
            }
            for (var i = 0; i < (item.VersionCorrections?.Count ?? 0); i++)
            {
                var path = $"versionCorrections[{i}]";
                var (correction, issues) = VersionCorrections.Validate(item.VersionCorrections![i] as JsonObject ?? []);
                errors.AddRange(issues.Select(issue => new PreviewIssue(issue.Code, issue.Message, item.Ref, string.IsNullOrEmpty(issue.Field) ? path : $"{path}.{issue.Field}")));
                if (correction is null || removedMeanwhile.Contains((item.Ref, correction.VersionId)))
                {
                    continue;
                }
                if (item.Action != ProposalAction.Edit || !current.TryGetValue(correction.VersionId, out var existing))
                {
                    errors.Add(new PreviewIssue("version_not_found", "This file version is not a published version of the video.", item.Ref, $"{path}.versionId"));
                    continue;
                }
                var values = ValuesOf(existing.v);
                var changed = VersionCorrections.ChangedFields(values, correction);
                if (changed.Count == 0)
                {
                    continue;
                }
                var after = VersionCorrections.Apply(values, correction);
                views.Add(new ProposedVersionView(existing.Hash, after.Label, after.FileSize, after.Width, after.Height, after.DurationSeconds,
                    ProposedVersionStatuses.Correct, correction.VersionId, VersionDetailsView.Of(values), changed));
            }
            var added = 0;
            foreach (var (_, index, version) in parsed.Where(p => p.Item.Ref == item.Ref))
            {
                var status = "new";
                if (live.TryGetValue(version.Oshash, out var owner) && !(owner.VideoId == item.Ref && removedIds.Contains(owner.VersionId)))
                {
                    if (item.Action.LocksRecord() && owner.VideoId == item.Ref)
                    {
                        // First published match wins: the identical association is reused without a new version.
                        status = "already_live";
                    }
                    else if (archivedOwners.Contains(owner.VideoId))
                    {
                        errors.Add(new PreviewIssue(HashModeration.HashGuard.Reserved,
                            "This OSHash is reserved for a file version of an archived video. A Moderator or Administrator can move it with a reassignment.", item.Ref, $"versions[{index}].oshash"));
                    }
                    else
                    {
                        errors.Add(new PreviewIssue(HashConflict,
                            "This OSHash already belongs to another video. The published match stays unchanged. Report the match if it is wrong.", item.Ref, $"versions[{index}].oshash")
                        {
                            ConflictAssociation = owner.Association,
                        });
                    }
                }
                else if (blocked.Contains(version.Oshash))
                {
                    errors.Add(new PreviewIssue(HashModeration.HashGuard.Blocked,
                        "A Moderator blocked this OSHash as a known collision. It cannot be assigned while the block is active.", item.Ref, $"versions[{index}].oshash"));
                }
                if (status == "new")
                {
                    added++;
                }
                views.Add(new ProposedVersionView(version.Oshash, version.Label, version.FileSize, version.Width, version.Height, version.DurationSeconds, status));
            }
            if (!VersionLimit.Fits(current.Count, added, removedIds.Count))
            {
                // The refusal identifies the affected video (vision: version limit): its title, ID, and the resulting count.
                var title = item.Document["title"] is JsonValue t && t.TryGetValue<string>(out var text) && text.Length > 0 ? text : item.Ref;
                errors.Add(new PreviewIssue("version_limit_reached",
                    $"{title} ({item.Ref}) would have {current.Count - removedIds.Count + added} file versions. A video can have at most {CatalogLimits.MaxVersionsPerVideo}, so nothing was changed.",
                    item.Ref, "versions"));
            }
            if (item.Action == ProposalAction.Edit && current.Count > 0 && current.Count - removedIds.Count + added == 0)
            {
                archived.Add(item.Ref);
            }
            result[item.Ref] = views;
        }
        return (result, archived);
    }

    /// <summary>
    /// A reactivation with an empty document reactivates the archived record unchanged: the archived document and its
    /// revision fill it in, so a contributor need not reenter the existing metadata.
    /// </summary>
    private async Task<IReadOnlyList<ProposalItem>> FillReactivationsAsync(IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        var empty = items.Where(i => i.Action == ProposalAction.Reactivate && i.Document.Count == 0).Select(i => i.Ref).ToArray();
        if (empty.Length == 0)
        {
            return items;
        }
        var archived = await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => empty.Contains(r.Id) && r.State == RecordStates.Archived)
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);
        return [.. items.Select(i => i.Action == ProposalAction.Reactivate && i.Document.Count == 0 && archived.TryGetValue(i.Ref, out var record) && record.Type == i.Type.ToWire()
            ? i with { Document = JsonNode.Parse(record.Document)!.AsObject(), BaseRevision = i.BaseRevision ?? record.Revision }
            : i)];
    }

    /// <summary>The names an item introduces: all names of a new record, and new or renamed names of an edit.</summary>
    public static IReadOnlyList<string> IntroducedNames(ProposalItem item, RecordDocument proposed, RecordDocument? current)
    {
        var names = proposed.AllNames.Where(n => n.Length > 0).ToList();
        if (item.Action == ProposalAction.Create || current is null)
        {
            return names;
        }
        var existing = current.AllNames.Select(NameNormalizer.CaseKey).ToHashSet(StringComparer.Ordinal);
        return [.. names.Where(n => !existing.Contains(NameNormalizer.CaseKey(n)))];
    }

    private async Task<IReadOnlyList<DuplicateFlag>> FindDuplicatesAsync(
        List<ProposalItem> items, Dictionary<string, ValidatedDocument> validated, Dictionary<string, RecordDocument> current, Guid? submission,
        bool skipPending, ContentReports.RestrictionSnapshot restricted, CancellationToken cancellationToken)
    {
        var introduced = items
            .Select(i => (Item: i, Names: IntroducedNames(i, validated[i.Ref].Document, current.GetValueOrDefault(i.Ref))))
            .Where(p => p.Names.Count > 0)
            .ToList();
        if (introduced.Count == 0)
        {
            return [];
        }
        var types = introduced.Select(p => p.Item.Type.ToWire()).Distinct().ToArray();
        var keys = introduced.SelectMany(p => p.Names).Select(NameNormalizer.MatchKey).Where(k => k.Length > 0).Distinct().ToArray();

        // Candidates share a matching key or are trigram-similar; the shared rules in NameMatching decide.
        // Archived records count too: the author can request reactivation instead of creating a duplicate.
        // At most 500 candidates are compared, ordered by match quality in PostgreSQL: every exact key match
        // first, then the most similar names, so a flood of similar names never pushes an exact or closest match out.
        var published = await db.QueryAsync("""
            WITH hits AS (
                SELECT n.record_id, n.record_type, r.state, n.match_key = ANY(@keys) AS exact,
                       (SELECT max(similarity(n.match_key, k)) FROM unnest(@keys) AS k) AS score
                FROM record_names n JOIN records r ON r.id = n.record_id
                WHERE r.state IN ('published', 'archived') AND n.record_type = ANY(@types)
                  AND (n.match_key = ANY(@keys) OR n.match_key % ANY(@keys)))
            SELECT record_id, record_type, state
            FROM hits
            GROUP BY record_id, record_type, state
            ORDER BY bool_or(exact) DESC, max(score) DESC, record_id
            LIMIT 500
            """, r => (Id: r.GetString(0), Type: r.GetString(1), State: r.GetString(2)), cancellationToken,
            RawSql.Param("types", types), RawSql.Param("keys", keys));
        var publishedIds = published.Select(p => p.Id).ToArray();
        var archivedIds = published.Where(p => p.State == RecordStates.Archived).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var archival = await requests.ArchivalStatesAsync(archivedIds, cancellationToken);
        // Withheld records and hidden names never appear as potential duplicates.
        var publishedNames = (await db.Set<RecordNameEntity>().AsNoTracking()
            .Where(n => publishedIds.Contains(n.RecordId))
            .ToListAsync(cancellationToken))
            .Where(n => !restricted.IsWithheld(n.RecordId) && !restricted.HidesName(n.RecordId, n.NameKey))
            .ToList();
        // A recheck of an open submission only looks for problems with the published catalog; matches with other
        // pending work never become issues, and reading them would cost each recheck as much as the flood it checks.
        var pending = skipPending ? [] : await db.QueryAsync("""
            SELECT n.submission_id, n.ref, n.record_type, n.name
            FROM submission_names n JOIN submissions s ON s.id = n.submission_id
            WHERE s.status = 'pending' AND n.record_type = ANY(@types) AND (@self::uuid IS NULL OR n.submission_id <> @self::uuid)
              AND (n.match_key = ANY(@keys) OR n.match_key % ANY(@keys))
            ORDER BY n.match_key = ANY(@keys) DESC, (SELECT max(similarity(n.match_key, k)) FROM unnest(@keys) AS k) DESC, n.submission_id, n.ref
            LIMIT 500
            """, r => (Submission: r.GetGuid(0), Ref: r.GetString(1), Type: r.GetString(2), Name: r.GetString(3)), cancellationToken,
            RawSql.Param("types", types), RawSql.Param("keys", keys), RawSql.Param("self", NpgsqlTypes.NpgsqlDbType.Uuid, submission));

        var flags = new List<DuplicateFlag>();
        foreach (var (item, names) in introduced)
        {
            var type = item.Type.ToWire();
            var matches = new List<DuplicateMatch>();
            string? proposedName = null;
            foreach (var candidate in publishedNames.Where(n => n.RecordType == type && n.RecordId != item.Ref).GroupBy(n => n.RecordId, StringComparer.Ordinal))
            {
                if (NameMatching.Best(names, candidate.OrderBy(n => n.Position).Select(n => n.Name), item.Type) is { } match)
                {
                    var primary = candidate.OrderBy(n => n.Position).First().Name;
                    matches.Add(archivedIds.Contains(candidate.Key)
                        ? new DuplicateMatch(DuplicateKinds.Archived, Wire(match.Strength), candidate.Key, primary, match.MatchedName, DuplicateKinds.RequestReactivation,
                            RequiresOshash: item.Type == RecordType.Video ? archival.GetValueOrDefault(candidate.Key)?.RequiresOshash ?? false : null)
                        : new DuplicateMatch(DuplicateKinds.Published, Wire(match.Strength), candidate.Key, primary, match.MatchedName));
                    proposedName ??= match.Name;
                }
            }
            foreach (var candidate in pending.Where(p => p.Type == type).GroupBy(p => (p.Submission, p.Ref)))
            {
                if (NameMatching.Best(names, candidate.Select(c => c.Name), item.Type) is { } match)
                {
                    matches.Add(new DuplicateMatch(DuplicateKinds.Pending, Wire(match.Strength), NextStep: DuplicateKinds.RetryAfterReview, SubmissionId: candidate.Key.Submission));
                    proposedName ??= match.Name;
                }
            }
            if (matches.Count > 0)
            {
                flags.Add(new DuplicateFlag(item.Ref, type, proposedName!, matches.Any(m => m.Kind is DuplicateKinds.Published or DuplicateKinds.Archived), item.Explanation,
                    [.. matches.OrderBy(m => m.Kind, StringComparer.Ordinal).ThenBy(m => m.Strength, StringComparer.Ordinal).ThenBy(m => m.RecordId, StringComparer.Ordinal)]));
            }
        }
        return flags;
    }

    private static string Wire(NameMatchStrength strength) => strength switch
    {
        NameMatchStrength.Exact => "exact",
        NameMatchStrength.Normalized => "normalized",
        _ => "similar",
    };
}
