using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Core.Profiles;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;

namespace Metashare.Server.Features.Profiles;

/// <summary>A proposed record for the claim check: its reference, type, action, normalized document, and the published document of an edit.</summary>
public sealed record ClaimCandidate(string Ref, RecordType Type, ProposalAction Action, JsonObject Document, JsonObject? Current);

/// <summary>
/// The external ID claims of the share (vision: external IDs). One row per record type, external system, and exact
/// ID in <c>record_external_ids</c>, held either by a published or archived record or by an open submission, with
/// the primary key as the last line of defense. A submission claims the IDs it introduces together with its record
/// locks and gives them up with them; a private draft claims nothing. Archival keeps a record's rows, so an archived
/// ID stays assigned. Conflicts with another member's submission disclose only the kind and the next step.
/// </summary>
/// <summary>
/// Who holds an external ID a proposal wants: a record (<c>kind = record</c>) with its type and state, and its display
/// name when it is published, which every catalog reader may see; or another open submission (<c>kind =
/// pending_proposal</c>) with nothing else, so pending work of other members is never disclosed. A record withheld after a
/// content report (<c>kind = unavailable_record</c>) gives only its type: members learn neither its ID, state, nor name
/// (decision record 0021).
/// </summary>
public sealed record ClaimHolder(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecordId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Type = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? State = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null)
{
    public const string RecordKind = "record";
    public const string PendingProposalKind = "pending_proposal";
    public const string UnavailableRecordKind = "unavailable_record";
}

public sealed class ExternalIdClaimService(MetashareDbContext db, TimeProvider clock, ProfileStore profiles, ContentReports.ContentRestrictions restrictions)
{
    /// <summary>Claims the IDs an accepted submission revision introduces, under the active profile.</summary>
    public async Task ClaimForSubmissionAsync(Guid submissionId, EvaluatedProposal evaluation, CancellationToken cancellationToken)
    {
        var profile = await profiles.GetActiveAsync(cancellationToken);
        // An edit and a reactivation both start from the record's current document, whose IDs the record already holds.
        var editIds = evaluation.NormalizedItems.Where(i => i.Action.LocksRecord()).Select(i => i.Ref).ToArray();
        var current = await db.Set<Catalog.RecordEntity>().AsNoTracking()
            .Where(r => editIds.Contains(r.Id)).Select(r => new { r.Id, r.Document })
            .ToDictionaryAsync(r => r.Id, r => JsonNode.Parse(r.Document)!.AsObject(), StringComparer.Ordinal, cancellationToken);
        await ClaimForSubmissionAsync(submissionId,
            [.. evaluation.NormalizedItems.Select(i => new ClaimCandidate(i.Ref, i.Type, i.Action, i.Document, current.GetValueOrDefault(i.Ref)))],
            profile.Definition, cancellationToken);
    }

    /// <summary>Every claim problem of a final set of records, per record and field.</summary>
    public async Task<IReadOnlyList<PreviewIssue>> CheckAsync(IReadOnlyList<ClaimCandidate> items, ProfileDefinition profile, Guid? submission, CancellationToken cancellationToken)
    {
        var issues = new List<PreviewIssue>();
        var claims = Claims(items, profile);
        if (claims.Count == 0)
        {
            return issues;
        }
        foreach (var group in claims.GroupBy(c => c.Claim.Key).Where(g => g.Count() > 1))
        {
            foreach (var (item, claim) in group.Skip(1))
            {
                issues.Add(new PreviewIssue(ExternalIdClaims.Taken, $"Another record in this proposal already has this {claim.System} ID.", item.Ref, claim.Slot));
            }
        }
        var rows = await LoadAsync(claims.Select(c => c.Claim), cancellationToken);
        var released = ReleasedByProposal(items, profile);
        // A withheld record keeps its claims, but nothing identifies it (vision: community content reports).
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        foreach (var (item, claim) in claims)
        {
            if (!rows.TryGetValue(claim.Key, out var row) || row.SubmissionId == submission && submission is not null)
            {
                continue;
            }
            if (row.RecordId is { } holder)
            {
                if (holder == item.Ref || released.Contains((holder, claim.Key)))
                {
                    continue;
                }
                if (snapshot.IsWithheld(holder))
                {
                    issues.Add(new PreviewIssue(ExternalIdClaims.Taken,
                        $"The {claim.System} ID {claim.Id} already belongs to another {Noun(claim.Type)}. Check the ID, or report the problem to a moderator.",
                        item.Ref, claim.Slot, new ClaimHolder(ClaimHolder.UnavailableRecordKind, Type: claim.Type.ToWire())));
                    continue;
                }
                var published = row.State == "published";
                issues.Add(new PreviewIssue(ExternalIdClaims.Taken, published
                    ? $"The {claim.System} ID {claim.Id} already belongs to the {Noun(claim.Type)} {holder}. Link to it or edit that record instead."
                    : $"The {claim.System} ID {claim.Id} belongs to the archived {Noun(claim.Type)} {holder}. Request its reactivation instead.",
                    item.Ref, claim.Slot,
                    new ClaimHolder(ClaimHolder.RecordKind, holder, claim.Type.ToWire(), row.State, published ? NameOf(claim.Type, row.Document) : null)));
            }
            else
            {
                // Another member's pending claim: only the conflict type and the next step.
                issues.Add(new PreviewIssue(ExternalIdClaims.Pending,
                    $"Another open submission claims this {claim.System} ID. Try again after it has been reviewed.", item.Ref, claim.Slot,
                    new ClaimHolder(ClaimHolder.PendingProposalKind)));
            }
        }
        return issues;
    }

    /// <summary>
    /// Replaces the claims of an open submission with the IDs its current revision introduces. All are claimed or
    /// none: a claim held elsewhere, also by a concurrent transaction, fails with 409 <c>external_id_taken</c>.
    /// </summary>
    public async Task ClaimForSubmissionAsync(Guid submissionId, IReadOnlyList<ClaimCandidate> items, ProfileDefinition profile, CancellationToken cancellationToken)
    {
        await ReleaseSubmissionAsync(submissionId, cancellationToken);
        var released = ReleasedByProposal(items, profile);
        var claims = Claims(items, profile).Where(c => !released.Any(r => r.Key == c.Claim.Key)).ToList();
        await InsertAsync(claims.Select(c => (c.Claim, c.Item.Ref, (string?)null, (Guid?)submissionId)).ToList(), cancellationToken);
    }

    /// <summary>Releases every claim of a submission. Deleting by submission ID can never release another holder's claim.</summary>
    public Task<int> ReleaseSubmissionAsync(Guid submissionId, CancellationToken cancellationToken) =>
        db.Set<ExternalIdClaimEntity>().Where(c => c.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>
    /// Rewrites the rows of published records in the publication transaction: the old rows of edited records go, the
    /// IDs of every written document are inserted. The submission's own claims must be released first.
    /// </summary>
    public async Task WriteRecordsAsync(IReadOnlyCollection<string> editedIds, IReadOnlyList<(string RecordId, RecordDocument Document)> written, ProfileDefinition profile, CancellationToken cancellationToken)
    {
        var ids = editedIds.ToArray();
        await db.Set<ExternalIdClaimEntity>().Where(c => c.RecordId != null && ids.Contains(c.RecordId)).ExecuteDeleteAsync(cancellationToken);
        var rows = written.SelectMany(w => ExternalIdClaims.Of(w.Document.Type, w.Document.ToJson(), profile)
            .Select(c => (c, w.RecordId, (string?)w.RecordId, (Guid?)null))).ToList();
        await InsertAsync(rows, cancellationToken);
    }

    private async Task InsertAsync(List<(ExternalIdClaim Claim, string Ref, string? RecordId, Guid? SubmissionId)> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return;
        }
        var now = clock.GetUtcNow();
        // ON CONFLICT DO NOTHING waits for a competing insert of the same key to commit and then skips the row, so a
        // shortfall means the claim is held elsewhere; the transaction is not aborted and the caller reports a conflict.
        var inserted = await db.ExecuteAsync("""
            INSERT INTO record_external_ids (record_type, system, external_id, slot, ref, record_id, submission_id, claimed_at)
            SELECT t, s, i, sl, rf, rec, sub, @now FROM unnest(@types, @systems, @ids, @slots, @refs, @records, @submissions) AS u(t, s, i, sl, rf, rec, sub)
            ON CONFLICT DO NOTHING
            """, cancellationToken,
            RawSql.Param("types", TextArray, rows.Select(r => r.Claim.Type.ToWire()).ToArray()),
            RawSql.Param("systems", TextArray, rows.Select(r => r.Claim.System).ToArray()),
            RawSql.Param("ids", TextArray, rows.Select(r => r.Claim.Id).ToArray()),
            RawSql.Param("slots", TextArray, rows.Select(r => r.Claim.Slot).ToArray()),
            RawSql.Param("refs", TextArray, rows.Select(r => r.Ref).ToArray()),
            RawSql.Param("records", TextArray, rows.Select(r => r.RecordId).ToArray()),
            RawSql.Param("submissions", NpgsqlDbType.Array | NpgsqlDbType.Uuid, rows.Select(r => r.SubmissionId).ToArray()),
            RawSql.Param("now", NpgsqlDbType.TimestampTz, now));
        if (inserted < rows.Count)
        {
            throw new MetashareException(ErrorKind.Conflict, ExternalIdClaims.Taken,
                "An external ID of this proposal was claimed by another record or submission in the meantime. Preview again to see which one.");
        }
    }

    private const NpgsqlDbType TextArray = NpgsqlDbType.Array | NpgsqlDbType.Text;

    private static List<(ClaimCandidate Item, ExternalIdClaim Claim)> Claims(IReadOnlyList<ClaimCandidate> items, ProfileDefinition profile) =>
        [.. items.SelectMany(i => ExternalIdClaims.Introduced(i.Type, i.Document, i.Current, profile).Select(c => (i, c)))];

    /// <summary>IDs held by records this proposal edits and gives up, so another record of the same proposal can take them.</summary>
    private static HashSet<(string Holder, (RecordType, string, string) Key)> ReleasedByProposal(IReadOnlyList<ClaimCandidate> items, ProfileDefinition profile)
    {
        var released = new HashSet<(string, (RecordType, string, string))>();
        foreach (var item in items.Where(i => i.Action.LocksRecord() && i.Current is not null))
        {
            var kept = ExternalIdClaims.Of(item.Type, item.Document, profile).Select(c => c.Key).ToHashSet();
            foreach (var held in ExternalIdClaims.Of(item.Type, item.Current!, profile).Where(c => !kept.Contains(c.Key)))
            {
                released.Add((item.Ref, held.Key));
            }
        }
        return released;
    }

    private sealed record ClaimRow(string? RecordId, Guid? SubmissionId, string? State, string? Document);

    private static string? NameOf(RecordType type, string? document) =>
        document is not null && JsonNode.Parse(document)?[type.PrimaryField()] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private async Task<Dictionary<(RecordType, string, string), ClaimRow>> LoadAsync(IEnumerable<ExternalIdClaim> claims, CancellationToken cancellationToken)
    {
        var list = claims.ToList();
        var ids = list.Select(c => c.Id).Distinct(StringComparer.Ordinal).ToArray();
        var rows = await db.QueryAsync("""
            SELECT c.record_type, c.system, c.external_id, c.record_id, c.submission_id, r.state,
                   CASE WHEN r.state = 'published' THEN r.document::text END
            FROM record_external_ids c LEFT JOIN records r ON r.id = c.record_id
            WHERE c.external_id = ANY(@ids)
            """, r => (Type: r.GetString(0), System: r.GetString(1), Id: r.GetString(2),
                Row: new ClaimRow(r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.IsDBNull(5) ? null : r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetString(6))),
            cancellationToken, RawSql.Param("ids", ids));
        var result = new Dictionary<(RecordType, string, string), ClaimRow>();
        foreach (var row in rows)
        {
            if (RecordTypes.TryParse(row.Type, out var type))
            {
                result[(type, row.System, row.Id)] = row.Row;
            }
        }
        return result;
    }

    private static string Noun(RecordType type) => type == RecordType.Person ? "person" : type.ToWire();
}
