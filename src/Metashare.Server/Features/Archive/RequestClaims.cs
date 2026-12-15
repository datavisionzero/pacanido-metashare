using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Metashare.Server.Features.Archive;

public static class RequestClaimKinds
{
    public const string Archival = "archival";
    public const string Reassignment = "reassignment";
}

/// <summary>
/// The single-record request an open submission makes: an archival request for <see cref="RecordId"/>, or a request to
/// move the reserved <see cref="Hash"/> to the published video <see cref="RecordId"/>. Partial unique indexes allow one
/// open archival request per record and one open reassignment request per hash.
/// </summary>
public sealed class RequestClaimEntity
{
    public Guid SubmissionId { get; set; }

    public string Kind { get; set; } = RequestClaimKinds.Archival;

    public string RecordId { get; set; } = "";

    public string? Hash { get; set; }

    public DateTimeOffset ClaimedAt { get; set; }
}

internal sealed class RequestClaimEntityConfiguration : IEntityTypeConfiguration<RequestClaimEntity>
{
    public void Configure(EntityTypeBuilder<RequestClaimEntity> builder)
    {
        builder.ToTable("request_claims");
        builder.HasKey(c => c.SubmissionId);
    }
}

/// <summary>
/// The claims of archival and reassignment requests (decision record 0019). They are set with the submission or
/// revision and released by <see cref="SubmissionCloser.ReleaseAsync"/> on every way out of the open state, together
/// with record locks and name claims. A request becomes obsolete when the record is archived independently (a redundant
/// archival request), when its target video leaves publication, or when the reservation of its hash ends; such a
/// request closes with a notice to its author, without revealing anything about other members' requests.
/// </summary>
public sealed class RequestClaims(MetashareDbContext db, TimeProvider clock, SubmissionCloser closer, INotifier notifier)
{
    public const string ArchivalRequestOpen = "archival_request_open";
    public const string ReassignmentRequestOpen = "reassignment_request_open";

    /// <summary>The claim a proposal needs, or null for a proposal without an archival or reassignment request.</summary>
    public static RequestClaimEntity? ClaimOf(Guid submissionId, IReadOnlyList<ProposalItem> items, DateTimeOffset now)
    {
        var item = items.FirstOrDefault(i => i.Action.IsStandaloneRequest());
        if (item is null)
        {
            return null;
        }
        return new RequestClaimEntity
        {
            SubmissionId = submissionId,
            Kind = item.Action == ProposalAction.Archive ? RequestClaimKinds.Archival : RequestClaimKinds.Reassignment,
            RecordId = item.Ref,
            Hash = item.Action == ProposalAction.Reassign ? RequestedHash(item) : null,
            ClaimedAt = now,
        };
    }

    /// <summary>The OSHash a reassignment request names, lowercased as stored.</summary>
    public static string? RequestedHash(ProposalItem item) =>
        item.Versions is [System.Text.Json.Nodes.JsonObject version, ..] && version["oshash"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var hash)
            ? hash.Trim().ToLowerInvariant()
            : null;

    /// <summary>
    /// Makes the submission hold exactly the claim its proposal needs. A competing open request on the same record or
    /// hash throws <see cref="ArchivalRequestOpen"/> or <see cref="ReassignmentRequestOpen"/>; the partial unique
    /// indexes decide races.
    /// </summary>
    public async Task SetAsync(Guid submissionId, IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        await ReleaseAsync(submissionId, cancellationToken);
        if (ClaimOf(submissionId, items, clock.GetUtcNow()) is not { } claim)
        {
            return;
        }
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO request_claims (submission_id, kind, record_id, hash, claimed_at)
            VALUES ({claim.SubmissionId}, {claim.Kind}, {claim.RecordId}, {claim.Hash}, {claim.ClaimedAt})
            ON CONFLICT DO NOTHING
            """, cancellationToken);
        if (inserted == 0)
        {
            throw claim.Kind == RequestClaimKinds.Archival ? ArchivalOpenError() : ReassignmentOpenError();
        }
    }

    public Task<int> ReleaseAsync(Guid submissionId, CancellationToken cancellationToken) =>
        db.Set<RequestClaimEntity>().Where(c => c.SubmissionId == submissionId).ExecuteDeleteAsync(cancellationToken);

    /// <summary>Closes the archival request on the record and the reassignment requests that target it.</summary>
    public async Task<IReadOnlyList<Guid>> CloseForRecordAsync(string recordId, Guid? except, CancellationToken cancellationToken)
    {
        var rows = await db.Set<RequestClaimEntity>().AsNoTracking()
            .Where(c => c.RecordId == recordId && c.SubmissionId != except).ToListAsync(cancellationToken);
        var closed = new List<Guid>();
        foreach (var claim in rows.OrderBy(c => c.SubmissionId))
        {
            var reason = claim.Kind == RequestClaimKinds.Archival ? CloseReasons.Archival : CloseReasons.RequestObsolete;
            if (await CloseObsoleteAsync(claim.SubmissionId, reason, recordId, cancellationToken))
            {
                closed.Add(claim.SubmissionId);
            }
        }
        return closed;
    }

    /// <summary>Closes the reassignment requests for hashes whose reservation ended.</summary>
    public async Task<IReadOnlyList<Guid>> CloseForHashesAsync(IReadOnlyCollection<string> hashes, Guid? except, CancellationToken cancellationToken)
    {
        if (hashes.Count == 0)
        {
            return [];
        }
        var values = hashes.Distinct(StringComparer.Ordinal).ToArray();
        var rows = await db.Set<RequestClaimEntity>().AsNoTracking()
            .Where(c => c.Kind == RequestClaimKinds.Reassignment && values.Contains(c.Hash!) && c.SubmissionId != except).ToListAsync(cancellationToken);
        var closed = new List<Guid>();
        foreach (var claim in rows.OrderBy(c => c.SubmissionId))
        {
            if (await CloseObsoleteAsync(claim.SubmissionId, CloseReasons.RequestObsolete, claim.RecordId, cancellationToken))
            {
                closed.Add(claim.SubmissionId);
            }
        }
        return closed;
    }

    /// <summary>
    /// Closes an obsolete request and tells its author. A request another transaction holds is skipped: that
    /// transaction is deciding or revising it and finds it obsolete itself.
    /// </summary>
    public async Task<bool> CloseObsoleteAsync(Guid submissionId, string reason, string recordId, CancellationToken cancellationToken)
    {
        var submission = await db.Set<SubmissionEntity>()
            .FromSql($"SELECT * FROM submissions WHERE id = {submissionId} AND status = 'pending' FOR UPDATE SKIP LOCKED")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (submission is null || !await closer.CloseAsync(submissionId, SubmissionStatuses.Closed, reason, null, null, cancellationToken))
        {
            return false;
        }
        notifier.Notify(submission.AuthorId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(submissionId),
            new { revision = submission.CurrentRevision, reason, recordId });
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Whether another open submission requests archival of the record.</summary>
    public Task<bool> ArchivalRequestedAsync(string recordId, Guid? except, CancellationToken cancellationToken) =>
        db.Set<RequestClaimEntity>().AnyAsync(c => c.Kind == RequestClaimKinds.Archival && c.RecordId == recordId && c.SubmissionId != except, cancellationToken);

    public static MetashareException ArchivalOpenError() =>
        new(ErrorKind.Conflict, ArchivalRequestOpen,
            "An archival request for this record is already open and awaits review. A second request is not needed.");

    public static MetashareException ReassignmentOpenError() =>
        new(ErrorKind.Conflict, ReassignmentRequestOpen,
            "A reassignment request for this OSHash is already open and awaits review. Only one can be open at a time.");
}
