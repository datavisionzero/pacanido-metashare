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
/// </summary>
public sealed record PublicationAttribution(
    string Kind,
    Guid AuthorId,
    Guid? ReviewerId = null,
    Guid? SubmissionId = null,
    int? SubmissionRevision = null,
    Role AuthorRole = Role.Contributor);

/// <summary>
/// The single write path of the published catalog (decision record 0002). Inside the caller's transaction it locks
/// the edited record rows, re-evaluates the whole proposal against the latest state, maps temporary references to
/// new record IDs, writes documents, revisions, and the derived <c>record_names</c> and <c>record_links</c> rows,
/// publishes proposed file versions (reusing an identical association that went live meanwhile), checks the source
/// document size of every affected video, and releases the submission's locks. Unique indexes are the last line of
/// defense.
/// </summary>
public sealed class PublicationService(
    MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator, RecordLockService locks, CatalogQueries queries, OpenSubmissionRecheck recheck,
    ExternalIdClaimService claims, ProfileStore profiles)
{
    public const int RecordIdLength = 16;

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
        var editIds = items.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).Order(StringComparer.Ordinal).ToArray();
        // Lock edited rows in a fixed order, so concurrent publications and submissions serialize without deadlocks.
        await locks.LockRowsAsync(editIds, cancellationToken);
        var locked = await db.Set<RecordEntity>()
            .Where(r => editIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);

        var evaluation = await evaluator.EvaluateAsync(items, outcome, (options ?? new EvaluationOptions()) with { Submission = attribution.SubmissionId }, cancellationToken);
        evaluation.ThrowIfInvalid();
        verify?.Invoke(evaluation);

        var now = clock.GetUtcNow();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in evaluation.NormalizedItems)
        {
            ids[item.Ref] = item.Action == ProposalAction.Create ? Secrets.NewId(RecordIdLength) : item.Ref;
        }

        var written = new List<(RecordEntity Record, RecordDocument Document, RecordDocument? Before, ProposalItem Item)>();
        foreach (var item in evaluation.NormalizedItems)
        {
            var document = RecordDocuments.FromJson(item.Type, RecordLinks.Rewrite(item.Type, item.Document, ids));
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
        foreach (var (record, document, _, _) in written)
        {
            db.Add(new RecordRevisionEntity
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

        // External IDs: the submission's claims pass to the published records in the same transaction. The primary key of
        // record_external_ids decides a race with another publication or submission.
        if (attribution.SubmissionId is { } claimant)
        {
            await claims.ReleaseSubmissionAsync(claimant, cancellationToken);
        }
        var profile = await profiles.GetActiveAsync(cancellationToken);
        await claims.WriteRecordsAsync(editIds, [.. written.Select(w => (w.Record.Id, w.Document))], profile.Definition, cancellationToken);

        await PublishVersionsAsync(evaluation, ids, attribution, now, cancellationToken);
        await CheckSourceSizesAsync(written.Select(w => (w.Record, w.Document, w.Before, w.Item)).ToList(), ids, cancellationToken);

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
    /// Publishes proposed versions with the proposal. An identical association that went live on the same video in
    /// the meantime is reused without a new version or confirmation; a hash live elsewhere was rejected by the
    /// evaluation. The unique index on live hashes decides a race with a standalone addition.
    /// </summary>
    private async Task PublishVersionsAsync(EvaluatedProposal evaluation, Dictionary<string, string> ids, PublicationAttribution attribution, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var record in evaluation.Records.Where(r => r.Versions is { Count: > 0 }))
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
                db.Add(new HashAssociationEntity
                {
                    Algorithm = OsHash.Algorithm,
                    Hash = proposed.Oshash,
                    VideoId = version.VideoId,
                    VersionId = version.Id,
                    State = AssociationStates.Live,
                    SuppliedBy = attribution.AuthorId,
                    SupplierRole = attribution.AuthorRole,
                    ConfirmationCount = 0,
                    CreatedAt = now,
                });
            }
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
    }

    /// <summary>
    /// Every written video, and every published video linking to a written shared record whose own document grew,
    /// must still fit the 2 MiB single-result limit of the Metadata Source API with all its linked records.
    /// </summary>
    private async Task CheckSourceSizesAsync(
        List<(RecordEntity Record, RecordDocument Document, RecordDocument? Before, ProposalItem Item)> written, Dictionary<string, string> ids, CancellationToken cancellationToken)
    {
        var refById = ids.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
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
        foreach (var chunk in videos.Order(StringComparer.Ordinal).Chunk(200))
        {
            var rows = await db.Set<RecordEntity>().AsNoTracking().Where(r => chunk.Contains(r.Id) && r.Type == "video").ToListAsync(cancellationToken);
            var documents = rows.ToDictionary(r => r.Id, r => (VideoDocument)RecordDocuments.Deserialize(RecordType.Video, r.Document), StringComparer.Ordinal);
            var linked = await LoadLinkedAsync(documents.Values, cancellationToken);
            var versions = await queries.LoadVersionsAsync(chunk, cancellationToken);
            foreach (var (id, document) in documents)
            {
                var complete = SourceDocuments.CompleteVideo(id, document, linked, versions[id].Select(CatalogQueries.Published));
                if (SourceDocuments.ByteSize(complete) > BatchBudget.SingleResultLimit)
                {
                    throw new MetashareException(ErrorKind.Validation, "document_too_large",
                        "This change would make a video's document with its linked records larger than 2 MiB, the most a library can receive. Remove links or shorten texts.")
                    {
                        Details = new Dictionary<string, object?> { ["recordId"] = id, ["ref"] = refById.GetValueOrDefault(id) },
                    };
                }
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

/// <summary>The derived index rows of a published document. Publication is the only writer.</summary>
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

    public static IEnumerable<RecordLinkEntity> Links(string recordId, RecordDocument document) =>
        RecordLinks.Of(document.Type, document.ToJson()).Select(l => new RecordLinkEntity
        {
            RecordId = recordId,
            Kind = l.Kind,
            TargetId = l.TargetId,
            Position = l.Position,
        });
}
