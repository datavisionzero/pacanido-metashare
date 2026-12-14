using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Catalog;

/// <summary>Who published a change and how: direct publication by the author, or approval by a reviewer.</summary>
public sealed record PublicationAttribution(string Kind, Guid AuthorId, Guid? ReviewerId = null, Guid? SubmissionId = null, int? SubmissionRevision = null);

/// <summary>
/// The single write path of the published catalog (decision record 0002). Inside the caller's transaction it locks
/// the edited record rows, re-evaluates the whole proposal against the latest state, writes documents, revisions,
/// and index rows, and releases the submission's locks. Unique indexes are the last line of defense.
/// </summary>
public sealed class PublicationService(MetashareDbContext db, TimeProvider clock, ProposalEvaluator evaluator)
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
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Publication must run inside a transaction.");
        }
        var editIds = items.Where(i => i.Action == ProposalAction.Edit).Select(i => i.Ref).Order(StringComparer.Ordinal).ToArray();
        // Lock edited rows in a fixed order, so concurrent publications and submissions serialize without deadlocks.
        var locked = await db.Set<RecordEntity>()
            .FromSql($"SELECT * FROM records WHERE id = ANY({editIds}) ORDER BY id FOR UPDATE")
            .ToDictionaryAsync(r => r.Id, StringComparer.Ordinal, cancellationToken);

        var evaluation = await evaluator.EvaluateAsync(items, outcome, attribution.SubmissionId, cancellationToken);
        evaluation.ThrowIfInvalid();
        verify?.Invoke(evaluation);

        var now = clock.GetUtcNow();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var written = new List<(RecordEntity Record, RecordDocument Document)>();
        foreach (var item in evaluation.NormalizedItems)
        {
            var document = RecordDocuments.FromJson(item.Type, item.Document);
            RecordEntity record;
            if (item.Action == ProposalAction.Create)
            {
                record = new RecordEntity
                {
                    Id = Secrets.NewId(RecordIdLength),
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
                record.Revision += 1;
            }
            record.Document = RecordDocuments.Serialize(document);
            record.SortKey = NameNormalizer.Normalize(document.Label);
            record.PublishedOn = document is VideoDocument { PublishedOn: { } day } && RecordValidator.TryParseDate(day, out var date) ? date : null;
            record.UpdatedAt = now;
            ids[item.Ref] = record.Id;
            written.Add((record, document));
        }
        await db.SaveChangesAsync(cancellationToken);

        // Derived index rows are rewritten for every written record in the same transaction.
        await db.Set<RecordNameEntity>().Where(n => editIds.Contains(n.RecordId)).ExecuteDeleteAsync(cancellationToken);
        foreach (var (record, document) in written)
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
            var scope = UniqueNames.ScopeFor(document);
            db.Add(new RecordNameEntity
            {
                RecordId = record.Id,
                Position = 0,
                RecordType = record.Type,
                Name = document.Label,
                NameKey = record.SortKey,
                UniqueScope = scope,
                UniqueKey = scope is null ? null : UniqueNames.KeyFor(document),
            });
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

        if (attribution.SubmissionId is { } submissionId)
        {
            await db.Set<RecordLockEntity>().Where(l => l.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);
        }
        return ids;
    }
}
