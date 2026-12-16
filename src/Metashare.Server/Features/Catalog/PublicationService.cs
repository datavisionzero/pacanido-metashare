using System.Globalization;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>
/// Who published a change and how: direct publication by the author, or approval by a reviewer.
/// <paramref name="AuthorRole"/> is the author's role at submission, which decides the confidence of new matches.
/// <paramref name="Reason"/> is the written reason of a direct moderation action, such as a direct reactivation.
/// </summary>
public sealed record PublicationAttribution(
    string Kind,
    Guid AuthorId,
    Guid? ReviewerId = null,
    Guid? SubmissionId = null,
    int? SubmissionRevision = null,
    Role AuthorRole = Role.Contributor,
    string? Reason = null);

/// <summary>
/// The single write path of the published catalog (decision record 0002). Inside the caller's transaction it locks
/// the edited record rows, re-evaluates the whole proposal against the latest state, maps temporary references to
/// new record IDs, writes documents, revisions, and the derived <c>record_names</c> and <c>record_links</c> rows,
/// deletes and publishes file versions (reusing an identical association that went live meanwhile, rechecking hash
/// blocks under the hash locks), archives a video that lost its last valid version in the same transaction, checks
/// the source document size of every affected video, and releases the submission's locks. Unique indexes are the last
/// line of defense.
/// </summary>
public sealed class PublicationService(
    MetashareDbContext db,
    TimeProvider clock,
    ProposalEvaluator evaluator,
    RecordLockService locks,
    CatalogQueries queries,
    OpenSubmissionRecheck recheck,
    HashModeration.HashGuard hashes,
    HashModeration.AssociationLifecycle associations,
    ExternalIdClaimService claims,
    ProfileStore profiles,
    Archive.ArchiveService archive,
    Archive.RequestPublisher requests,
    History.HistoryTimers history,
    IRecordIdSource recordIds,
    Images.ImageUseSeparation imageUses,
    PublishedRepresentationSchema schema)
{
    /// <summary>The archival reason stored when an approved or directly published edit removes the last valid version.</summary>
    public const string LastVersionRemovedReason = "The published edit removed the last valid file version of this video.";

    public const int RecordIdLength = 16;

    /// <summary>A published document that pacanido's pinned schema refuses.</summary>
    public const string SchemaMismatchCode = "schema_mismatch";

    /// <summary>A published artwork file larger than pacanido accepts.</summary>
    public const string ArtworkTooLargeCode = "artwork_too_large";

    /// <summary>
    /// Publishes the proposal and returns each reference with its record ID. Requires an open transaction.
    /// <paramref name="verify"/> runs after a successful evaluation, for example to compare a preview digest.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> PublishAsync(
        IReadOnlyList<ProposalItem> items,
        string outcome,
        PublicationAttribution attribution,
        Action<EvaluatedProposal>? verify,
        CancellationToken cancellationToken,
        EvaluationOptions? options = null)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Publication must run inside a transaction.");
        }
        if (items is [{ } request] && request.Action.IsStandaloneRequest())
        {
            // An approved archival or reassignment request changes no document; it has its own path.
            return await requests.PublishAsync(request, attribution, verify, cancellationToken);
        }
        // Edited and reactivated rows are written; both are locked FOR UPDATE.
        var editIds = items.Where(i => i.Action.LocksRecord()).Select(i => i.Ref).Order(StringComparer.Ordinal).ToArray();
        // Lock edited rows in a fixed order, so concurrent publications and submissions serialize without deadlocks.
        // Linked records are locked FOR SHARE in the same order, so none of them can be archived while this
        // publication links to it.
        await locks.LockRowsAsync(editIds, await LinkTargetsAsync(items, cancellationToken), cancellationToken);
        // Corrected versions are locked after their videos, so a concurrent confirmation cannot fill a field between the
        // evaluation and the correction, and the evaluation compares with the values that will be overwritten.
        await LockCorrectedVersionsAsync(items, cancellationToken);
        var locked = await db.Set<RecordEntity>()
            .Where(r => editIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);

        var evaluation = await evaluator.EvaluateAsync(items, outcome, (options ?? new EvaluationOptions()) with { Submission = attribution.SubmissionId, AuthorId = attribution.AuthorId }, cancellationToken);
        evaluation.ThrowIfInvalid();
        verify?.Invoke(evaluation);

        var now = clock.GetUtcNow();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in evaluation.NormalizedItems)
        {
            ids[item.Ref] = item.Action == ProposalAction.Create ? recordIds.NewRecordId(item.Ref) : item.Ref;
        }

        // A reused image gets its own use on each record it is published on (one ID and review status per approved use).
        // The write of a merge moves the retired record's uses to the survivor instead, with their visibility.
        IReadOnlyList<System.Text.Json.Nodes.JsonObject> separated = options?.MergeRewrite == true ? [.. evaluation.NormalizedItems.Select(i => i.Document)] : await imageUses.SeparateAsync(
            [.. evaluation.NormalizedItems.Select(i => new Images.PublishedArtworkItem(ids[i.Ref], i.Type, i.Document,
                locked.TryGetValue(i.Ref, out var current) ? System.Text.Json.Nodes.JsonNode.Parse(current.Document)!.AsObject() : null))],
            now, cancellationToken);

        var written = new List<(RecordEntity Record, RecordDocument Document, RecordDocument? Before, ProposalItem Item)>();
        foreach (var (item, artwork) in evaluation.NormalizedItems.Zip(separated))
        {
            var document = RecordDocuments.FromJson(item.Type, RecordLinks.Rewrite(item.Type, artwork, ids));
            RecordEntity record;
            RecordDocument? before = null;
            if (item.Action == ProposalAction.Create)
            {
                record = new RecordEntity
                {
                    Id = ids[item.Ref],
                    Type = item.Type.ToWire(),
                    State = RecordStates.Published,
                    Revision = 1,
                    CreatedAt = now,
                };
                db.Add(record);
            }
            else
            {
                record = locked[item.Ref];
                before = RecordDocuments.Deserialize(item.Type, record.Document);
                record.Revision += 1;
                // A reactivation republishes the archived record under its original ID.
                record.State = RecordStates.Published;
            }
            record.Document = RecordDocuments.Serialize(document);
            record.SortKey = NameNormalizer.Normalize(document.Label);
            record.PublishedOn = document is VideoDocument { PublishedOn: { } day } && RecordValidator.TryParseDate(day, out var date) ? date : null;
            record.UpdatedAt = now;
            written.Add((record, document, before, item));
        }
        await db.SaveChangesAsync(cancellationToken);

        // Derived index rows are rewritten for every written record in the same transaction.
        await db.Set<RecordNameEntity>().Where(n => editIds.Contains(n.RecordId)).ExecuteDeleteAsync(cancellationToken);
        await db.Set<RecordLinkEntity>().Where(l => editIds.Contains(l.RecordId)).ExecuteDeleteAsync(cancellationToken);
        var revisions = new Dictionary<string, RecordRevisionEntity>(StringComparer.Ordinal);
        foreach (var (record, document, _, _) in written)
        {
            db.Add(revisions[record.Id] = new RecordRevisionEntity
            {
                RecordId = record.Id,
                Revision = record.Revision,
                Document = record.Document,
                Kind = attribution.Kind,
                AuthorId = attribution.AuthorId,
                ReviewerId = attribution.ReviewerId,
                SubmissionId = attribution.SubmissionId,
                SubmissionRevision = attribution.SubmissionRevision,
                PublishedAt = now,
                // The profile the evaluation validated the document against, kept for restoration.
                ProfileId = evaluation.ProfileId,
                ProfileRevision = evaluation.ProfileRevision,
            });
            db.AddRange(IndexRows.Names(record.Id, document));
            db.AddRange(IndexRows.Links(record.Id, document));
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "record_names_unique_name_key"))
        {
            throw new MetashareException(ErrorKind.Conflict, "name_taken",
                "A published record of this type already uses one of these names. Names are unique regardless of case.");
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsConstraint(ex, DatabaseErrors.LinkTargetLive))
        {
            throw ReferenceMerged();
        }

        // History retention: each earlier revision of an edited record is no longer current and expires 30 days after its
        // own publication; an approval keeps its detailed comparison and feedback for 30 days from now.
        await history.ScheduleRevisionExpiryAsync([.. written.Where(w => w.Before is not null).Select(w => (w.Record.Id, w.Record.Revision - 1))], cancellationToken);
        if (attribution.SubmissionId is { } approved)
        {
            await history.ScheduleApprovalDetailsExpiryAsync(approved, now, cancellationToken);
        }

        // External IDs: the submission's claims pass to the published records in the same transaction. The primary key of
        // record_external_ids decides a race with another publication or submission.
        if (attribution.SubmissionId is { } claimant)
        {
            await claims.ReleaseSubmissionAsync(claimant, cancellationToken);
        }
        var profile = await profiles.GetActiveAsync(cancellationToken);
        await claims.WriteRecordsAsync(editIds, [.. written.Select(w => (w.Record.Id, w.Document))], profile.Definition, cancellationToken);

        var (liveBefore, added) = await PublishVersionsAsync(evaluation, ids, attribution, now, cancellationToken);
        // The revision shows what the change did to the video's file versions; the versions themselves keep their own state.
        foreach (var record in evaluation.Records.Where(r => r.Versions is { Count: > 0 }))
        {
            if (VersionChanges.Of(record.Versions!, added.GetValueOrDefault(ids[record.Ref]) ?? []) is { } changes)
            {
                revisions[ids[record.Ref]].VersionChanges = changes;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        await CheckSourceSizesAsync(written.Select(w => (w.Record, w.Document, w.Before, w.Item)).ToList(), ids, cancellationToken);
        await CheckArtworkSizesAsync([.. written.Select(w => (w.Record.Id, w.Document))], ids, cancellationToken);

        // Reactivation ends the current archival; the archive history keeps both events.
        foreach (var item in evaluation.NormalizedItems.Where(i => i.Action == ProposalAction.Reactivate))
        {
            await archive.EndCurrentAsync(item.Ref, Archive.ArchivalEndKinds.Reactivated, attribution.ReviewerId ?? attribution.AuthorId,
                attribution.Reason, attribution.SubmissionId, cancellationToken);
        }

        // A video without any valid version left is archived in this transaction. The evaluation under the row locks
        // predicted it, and the decision covered it (a Moderator's own direct publication or a manual review).
        await associations.ArchiveLostAsync(liveBefore, LastVersionRemovedReason, attribution.ReviewerId ?? attribution.AuthorId, attribution.SubmissionId, cancellationToken);

        if (attribution.SubmissionId is { } submissionId)
        {
            await locks.ReleaseAsync(submissionId, cancellationToken);
            await db.Set<SubmissionNameEntity>().Where(n => n.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);
        }

        // Open submissions the new state may affect are rechecked in the same transaction (conflicts found during review).
        var publishedHashes = evaluation.Records.SelectMany(r => r.Versions ?? []).Where(v => v.Status == "new").Select(v => v.Oshash).ToList();
        await recheck.AfterPublicationAsync([.. ids.Values], publishedHashes, attribution.SubmissionId, cancellationToken);
        return ids;
    }

    /// <summary>
    /// The existing records the proposal links to, from the documents as supplied and, for a reactivation that keeps
    /// the archived document, from the archived record.
    /// </summary>
    private async Task<IReadOnlyList<string>> LinkTargetsAsync(IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        var targets = ReferenceRules.Targets(items.Select(i => new ReferencedItem(i.Ref, i.Type, i.Action, i.Document))).ToHashSet(StringComparer.Ordinal);
        var unchanged = items.Where(i => i.Action == ProposalAction.Reactivate && i.Document.Count == 0).Select(i => i.Ref).ToArray();
        if (unchanged.Length > 0)
        {
            var archived = await db.Set<RecordEntity>().AsNoTracking().Where(r => unchanged.Contains(r.Id)).ToListAsync(cancellationToken);
            foreach (var record in archived)
            {
                targets.UnionWith(RecordLinks.Of(RecordTypes.Parse(record.Type), System.Text.Json.Nodes.JsonNode.Parse(record.Document)!.AsObject()).Select(l => l.TargetId));
            }
        }
        targets.ExceptWith(items.Where(i => i.Action == ProposalAction.Create).Select(i => i.Ref));
        return [.. targets];
    }

    /// <summary>Locks the published version rows that the proposal corrects, in a fixed order.</summary>
    private async Task LockCorrectedVersionsAsync(IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        var keys = items.Where(i => i.Action == ProposalAction.Edit && i.VersionCorrections is { Count: > 0 })
            .SelectMany(i => i.VersionCorrections!.Select(VersionCorrections.VersionIdOf).OfType<string>().Select(v => $"{i.Ref}/{v}"))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (keys.Length > 0)
        {
            await db.QueryAsync("SELECT 1 FROM video_versions WHERE video_id || '/' || id = ANY(@keys) ORDER BY video_id, id FOR UPDATE",
                r => r.GetInt32(0), cancellationToken, RawSql.Param("keys", keys));
        }
    }

    /// <summary>
    /// Deletes, corrects, and publishes versions with the proposal. Hash locks serialize this with blocks and other assignments;
    /// a block that became active meanwhile stops the whole publication. Deleted versions end first, so a hash can
    /// move to a new version in the same proposal. An identical association that went live on the same video in the
    /// meantime is reused without a new version or confirmation; a hash live elsewhere was rejected by the evaluation,
    /// and the unique index on live hashes decides a race with a standalone addition. A correction changes only the
    /// label and technical details of its locked version row, never the association, its supplier, or its
    /// confirmations. Returns the valid versions per edited video before the change, for the archival check, and the
    /// IDs of the versions added per video.
    /// </summary>
    private async Task<(Dictionary<string, int> LiveBefore, Dictionary<string, List<string>> Added)> PublishVersionsAsync(
        EvaluatedProposal evaluation, Dictionary<string, string> ids, PublicationAttribution attribution, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var withVersions = evaluation.Records.Where(r => r.Versions is { Count: > 0 }).ToList();
        var addedIds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (withVersions.Count == 0)
        {
            return ([], addedIds);
        }
        var added = withVersions.SelectMany(r => r.Versions!).Where(v => v.Status == "new").Select(v => v.Oshash).ToList();
        var removed = withVersions.SelectMany(r => r.Versions!).Where(v => v.Status == "remove").Select(v => v.Oshash).ToList();
        await hashes.LockAsync(added.Concat(removed), cancellationToken);
        if ((await hashes.BlockedAmongAsync(added, cancellationToken)).Count > 0)
        {
            throw new MetashareException(ErrorKind.Conflict, HashModeration.HashGuard.Blocked,
                "An OSHash of this proposal was blocked as a known collision in the meantime. Nothing was published.");
        }
        var edited = withVersions.Where(r => r.Action == ProposalAction.Edit.ToWire()).Select(r => r.Ref).ToArray();
        var liveBefore = await hashes.LiveCountsAsync(edited, cancellationToken);

        foreach (var record in withVersions.Where(r => r.Versions!.Any(v => v.Status == "remove")))
        {
            var versionIds = record.Versions!.Where(v => v.Status == "remove").Select(v => v.VersionId!).ToArray();
            var ending = await db.Set<HashAssociationEntity>()
                .Where(a => a.VideoId == record.Ref && versionIds.Contains(a.VersionId) && a.State == AssociationStates.Live)
                .ToListAsync(cancellationToken);
            await associations.EndAsync(ending, AssociationEndKinds.Removed, attribution.ReviewerId ?? attribution.AuthorId, null, cancellationToken);
        }

        foreach (var record in withVersions)
        {
            foreach (var corrected in record.Versions!.Where(v => v.Status == ProposedVersionStatuses.Correct))
            {
                var updated = await db.Set<VideoVersionEntity>()
                    .Where(v => v.VideoId == record.Ref && v.Id == corrected.VersionId && v.State == VersionStates.Published)
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(v => v.Label, corrected.Label)
                        .SetProperty(v => v.FileSize, corrected.FileSize)
                        .SetProperty(v => v.Width, corrected.Width)
                        .SetProperty(v => v.Height, corrected.Height)
                        .SetProperty(v => v.DurationSeconds, corrected.DurationSeconds), cancellationToken);
                if (updated != 1)
                {
                    // The row is locked and was evaluated as published; this guards against a broken invariant.
                    throw new InvalidOperationException("A corrected file version is no longer published.");
                }
            }
        }

        // Versions are saved before their associations: the model has no relationship between them, so EF Core would
        // not order the inserts by the foreign key.
        var pending = new List<(VideoVersionEntity Version, ProposedVersionView Proposed)>();
        foreach (var record in withVersions)
        {
            foreach (var proposed in record.Versions!.Where(v => v.Status == "new"))
            {
                var version = new VideoVersionEntity
                {
                    VideoId = ids[record.Ref],
                    Id = Secrets.NewId(VersionService.VersionIdLength),
                    Label = proposed.Label,
                    FileSize = proposed.FileSize,
                    Width = proposed.Width,
                    Height = proposed.Height,
                    DurationSeconds = proposed.DurationSeconds,
                    State = VersionStates.Published,
                    CreatedBy = attribution.AuthorId,
                    CreatedAt = now,
                };
                db.Add(version);
                pending.Add((version, proposed));
                (addedIds.TryGetValue(version.VideoId, out var list) ? list : addedIds[version.VideoId] = []).Add(version.Id);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (version, proposed) in pending)
        {
            db.Add(new HashAssociationEntity
            {
                Algorithm = OsHash.Algorithm,
                Hash = proposed.Oshash,
                VideoId = version.VideoId,
                VersionId = version.Id,
                State = AssociationStates.Live,
                SuppliedBy = attribution.AuthorId,
                SupplierRole = attribution.AuthorRole,
                CreatedAt = now,
            });
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "hash_associations_live_hash_key"))
        {
            throw new MetashareException(ErrorKind.Conflict, ProposalEvaluator.HashConflict,
                "An OSHash of this proposal went live on another video in the meantime. The published match stays unchanged.");
        }
        return (liveBefore, addedIds);
    }

    /// <summary>
    /// Every written video, and every published video linking to a written shared record whose own document grew,
    /// must still fit the 2 MiB single-result limit of the Metadata Source API with all its linked records.
    /// </summary>
    /// <summary>A link to a record that a merge retired while this publication was running.</summary>
    public static MetashareException ReferenceMerged() =>
        new(ErrorKind.Conflict, ProposalEvaluator.ReferenceMerged,
            "A linked record was merged into another record in the meantime. Nothing was published. Preview again to see the surviving record.");

    private async Task CheckSourceSizesAsync(
        List<(RecordEntity Record, RecordDocument Document, RecordDocument? Before, ProposalItem Item)> written, Dictionary<string, string> ids, CancellationToken cancellationToken)
    {
        var refById = ids.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
        // A written person, studio, category, genre, tag, or source is also a collection item of its own.
        foreach (var (record, document, _, _) in written.Where(w => w.Document is NamedRecordDocument))
        {
            var item = SourceDocuments.Named(record.Id, (NamedRecordDocument)document);
            switch (document)
            {
                case StudioDocument { OwnerPersonId: { } owner }:
                    item["ownerPersonId"] = owner;
                    break;
                case CategoryDocument { ParentId: { } parent }:
                    item["parentId"] = parent;
                    break;
                default:
                    break;
            }
            if (schema.CheckNamed(document.Type, item) is { } violation)
            {
                throw SchemaMismatch(record.Id, refById.GetValueOrDefault(record.Id), document.Type, FieldOf(violation.Pointer, 0), violation);
            }
        }
        var videos = written.Where(w => w.Document is VideoDocument).Select(w => w.Record.Id).ToHashSet(StringComparer.Ordinal);
        var grownShared = written
            .Where(w => w.Document is not VideoDocument && w.Before is not null
                && RecordDocuments.Serialize(w.Document).Length > RecordDocuments.Serialize(w.Before).Length)
            .Select(w => w.Record.Id).ToArray();
        if (grownShared.Length > 0)
        {
            // A person or source is linked directly; an owner or parent through the studios and categories it belongs to.
            var direct = await db.Set<RecordLinkEntity>().AsNoTracking()
                .Where(l => grownShared.Contains(l.TargetId))
                .Select(l => new { l.RecordId, l.Kind })
                .ToListAsync(cancellationToken);
            videos.UnionWith(direct.Where(l => l.Kind is not ("owner" or "parent")).Select(l => l.RecordId));
            var intermediates = direct.Where(l => l.Kind is "owner" or "parent").Select(l => l.RecordId).ToArray();
            videos.UnionWith(await db.Set<RecordLinkEntity>().AsNoTracking()
                .Where(l => intermediates.Contains(l.TargetId) && (l.Kind == "studio" || l.Kind == "category"))
                .Select(l => l.RecordId).ToListAsync(cancellationToken));
        }
        await CheckVideoSizesAsync(videos, refById, cancellationToken);
    }

    /// <summary>
    /// Checks that each published video's complete source document with its linked records and versions fits the 2 MiB
    /// single-result limit, for publication and for a merge that moves file versions onto a video.
    /// </summary>
    public async Task CheckVideoSizesAsync(IReadOnlyCollection<string> videos, IReadOnlyDictionary<string, string>? refById, CancellationToken cancellationToken)
    {
        if (videos.Count == 0)
        {
            return;
        }
        var profile = await profiles.GetActiveAsync(cancellationToken);
        foreach (var chunk in videos.Order(StringComparer.Ordinal).Chunk(200))
        {
            var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => chunk.Contains(r.Id) && r.Type == "video").ToListAsync(cancellationToken);
            var documents = rows.ToDictionary(r => r.Id, r => (VideoDocument)RecordDocuments.Deserialize(RecordType.Video, r.Document), StringComparer.Ordinal);
            var linked = await LoadLinkedAsync(documents.Values, cancellationToken);
            var versions = await queries.LoadVersionsAsync(chunk, cancellationToken);
            foreach (var (id, document) in documents)
            {
                var complete = SourceDocuments.CompleteVideo(id, document, linked, versions[id].Select(CatalogQueries.Published));
                if (SourceDocuments.ByteSize(complete) > BatchBudget.DocumentLimit)
                {
                    throw new MetashareException(ErrorKind.Validation, "document_too_large",
                        "This change would make a video's document with its linked records larger than 2 MiB, the most a library can receive. Remove links or shorten texts.")
                    {
                        Details = new Dictionary<string, object?> { ["recordId"] = id, ["ref"] = refById?.GetValueOrDefault(id) },
                    };
                }
                var published = versions[id].Select(CatalogQueries.Published).FirstOrDefault();
                if (schema.CheckVideo(SourceDocuments.WithProfile(complete, profile.Id, profile.PublisherRevision), published) is { } violation)
                {
                    var (recordId, type, field) = Offender(id, complete, violation.Pointer);
                    throw SchemaMismatch(recordId, refById?.GetValueOrDefault(recordId), type, field, violation);
                }
            }
        }
    }

    /// <summary>The record and field a pointer into a complete video document names: the video itself or a linked record.</summary>
    private static (string RecordId, RecordType Type, string? Field) Offender(string videoId, JsonObject complete, string pointer)
    {
        var segments = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && Collections.TryGetValue(segments[0], out var type) && int.TryParse(segments[1], CultureInfo.InvariantCulture, out var index)
            && complete[segments[0]] is JsonArray items && index < items.Count && items[index]?["id"] is JsonValue id && id.TryGetValue<string>(out var linked))
        {
            return (linked, type, FieldOf(pointer, 2));
        }
        return (videoId, RecordType.Video, segments switch
        {
            ["video", ..] => FieldOf(pointer, 1),
            ["previewImages", ..] => "imageIds",
            [{ } top, ..] => top,
            _ => null,
        });
    }

    private static readonly Dictionary<string, RecordType> Collections = new(StringComparer.Ordinal)
    {
        ["people"] = RecordType.Person,
        ["studios"] = RecordType.Studio,
        ["categories"] = RecordType.Category,
        ["genres"] = RecordType.Genre,
        ["tags"] = RecordType.Tag,
        ["sources"] = RecordType.Source,
    };

    /// <summary>The property name at a depth of a JSON pointer, or null.</summary>
    private static string? FieldOf(string pointer, int depth)
    {
        var segments = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > depth ? segments[depth].Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal) : null;
    }

    private static MetashareException SchemaMismatch(string recordId, string? reference, RecordType type, string? field, SchemaViolation violation) =>
        new(ErrorKind.Validation, SchemaMismatchCode,
            $"This change would publish a {(type == RecordType.Person ? "person" : type.ToWire())} that pacanido's metadata schema refuses"
            + (field is null ? "" : $" in {field}") + $": {violation.Message} Correct the value and try again. Nothing was published.")
        {
            Details = new Dictionary<string, object?>
            {
                ["recordId"] = recordId,
                ["ref"] = reference,
                ["type"] = type.ToWire(),
                ["field"] = field,
                ["pointer"] = violation.Pointer,
            },
        };

    /// <summary>
    /// Every artwork file a written record publishes must fit 16 MiB, the most pacanido accepts for one artwork file.
    /// Optimization keeps files far below this; the check names the image if a stored file ever exceeds it.
    /// </summary>
    private async Task CheckArtworkSizesAsync(IReadOnlyList<(string RecordId, RecordDocument Document)> written, Dictionary<string, string> ids, CancellationToken cancellationToken)
    {
        var images = written.SelectMany(w => ImageIds.Of(w.Document.Type, w.Document.ToJson()).Select(i => (w.RecordId, w.Document.Type, i.Field, i.ImageId))).ToList();
        if (images.Count == 0)
        {
            return;
        }
        var wanted = images.Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToArray();
        var sizes = (await db.QueryAsync(
                "SELECT u.id, f.byte_size FROM image_uses u JOIN image_files f ON f.sha256 = u.file_sha256 WHERE u.id = ANY(@ids)",
                r => (Id: r.GetString(0), Bytes: (long)r.GetInt32(1)), cancellationToken, RawSql.Param("ids", wanted)))
            .ToDictionary(r => r.Id, r => r.Bytes, StringComparer.Ordinal);
        var refById = ids.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
        foreach (var (recordId, type, field, imageId) in images)
        {
            if (sizes.TryGetValue(imageId, out var bytes) && bytes > ImageRules.MaxPublishedArtworkBytes)
            {
                throw new MetashareException(ErrorKind.Validation, ArtworkTooLargeCode,
                    $"The image {imageId} in {field} is {(bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture)} MB after optimization, "
                    + $"more than the {ImageRules.MaxPublishedArtworkBytes / (1024 * 1024)} MB a library accepts for one artwork file. Replace it with a smaller image. Nothing was published.")
                {
                    Details = new Dictionary<string, object?>
                    {
                        ["recordId"] = recordId,
                        ["ref"] = refById.GetValueOrDefault(recordId),
                        ["type"] = type.ToWire(),
                        ["field"] = field,
                        ["imageId"] = imageId,
                        ["bytes"] = bytes,
                        ["maximumBytes"] = ImageRules.MaxPublishedArtworkBytes,
                    },
                };
            }
        }
    }

    private async Task<Dictionary<string, RecordDocument>> LoadLinkedAsync(IEnumerable<VideoDocument> videos, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, RecordDocument>(StringComparer.Ordinal);
        var pending = videos.SelectMany(v => RecordLinks.Of(RecordType.Video, v.ToJson())).Select(l => l.TargetId).ToHashSet(StringComparer.Ordinal);
        // Two rounds: linked records, then the owners of studios and parents of categories.
        for (var round = 0; round < 2 && pending.Count > 0; round++)
        {
            var batch = pending.Where(id => !result.ContainsKey(id)).ToArray();
            var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => batch.Contains(r.Id) && r.State == RecordStates.Published).ToListAsync(cancellationToken);
            pending = [];
            foreach (var row in rows)
            {
                var document = RecordDocuments.Deserialize(RecordTypes.Parse(row.Type), row.Document);
                result[row.Id] = document;
                foreach (var link in RecordLinks.Of(document.Type, document.ToJson()))
                {
                    pending.Add(link.TargetId);
                }
            }
        }
        return result;
    }
}

/// <summary>The derived index rows of a published document. Publication and the merge of duplicates are the only writers.</summary>
public static class IndexRows
{
    public static IEnumerable<RecordNameEntity> Names(string recordId, RecordDocument document)
    {
        var scope = UniqueNames.ScopeFor(document);
        short position = 0;
        foreach (var name in document.AllNames)
        {
            var key = NameNormalizer.Normalize(name);
            yield return new RecordNameEntity
            {
                RecordId = recordId,
                Position = position,
                RecordType = document.Type.ToWire(),
                Name = name,
                NameKey = key,
                MatchKey = NameNormalizer.FoldUmlautSpellings(key),
                UniqueScope = position == 0 ? scope : null,
                UniqueKey = position == 0 && scope is not null ? UniqueNames.KeyFor(document) : null,
            };
            position++;
        }
    }

    /// <summary>
    /// Brings the link rows of one record in line with its document by deleting the links it lost, inserting the links
    /// it gained, and moving the positions of the others. Unchanged rows are not rewritten, so the link trigger, which
    /// refuses a new link to a retired or deleted record, checks only links that are new.
    /// </summary>
    public static async Task SyncLinksAsync(MetashareDbContext db, string recordId, RecordDocument document, CancellationToken cancellationToken)
    {
        var wanted = Links(recordId, document).ToDictionary(l => (l.Kind, l.TargetId));
        var existing = await db.Set<RecordLinkEntity>().Where(l => l.RecordId == recordId).ToListAsync(cancellationToken);
        foreach (var row in existing)
        {
            if (wanted.Remove((row.Kind, row.TargetId), out var kept))
            {
                row.Position = kept.Position;
            }
            else
            {
                db.Remove(row);
            }
        }
        db.AddRange(wanted.Values);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsConstraint(ex, DatabaseErrors.LinkTargetLive))
        {
            throw PublicationService.ReferenceMerged();
        }
    }

    public static IEnumerable<RecordLinkEntity> Links(string recordId, RecordDocument document) =>
        RecordLinks.Of(document.Type, document.ToJson()).Select(l => new RecordLinkEntity
        {
            RecordId = recordId,
            Kind = l.Kind,
            TargetId = l.TargetId,
            Position = l.Position,
        });
}
