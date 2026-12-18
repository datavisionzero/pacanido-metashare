using System.Globalization;
using System.Security.Cryptography;
using Metashare.Core.Access;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.Setup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// The member's submission list with keyset paging and the status feed (decision record 0022). The last page of the
/// list returns a checkpoint: a Data Protection payload of the member, the journal position when the list started,
/// and the issue time. The feed returns the submissions with journal entries after the checkpoint, each with its
/// current state and the events since then. A checkpoint or cursor older than seven days, or issued before the
/// latest restore, is expired (410); one that Metashare did not issue to this member is 400 <c>invalid_cursor</c>.
/// </summary>
public sealed class SubmissionFeed(
    MetashareDbContext db,
    TimeProvider clock,
    IDataProtectionProvider dataProtection,
    ContributionService contributions,
    SubmissionCommentService comments,
    ContributionApiViews views)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public static readonly TimeSpan CheckpointLifetime = TimeSpan.FromDays(7);

    /// <summary>Journal entries are kept a day longer than any checkpoint that could reach them.</summary>
    public static readonly TimeSpan JournalRetention = TimeSpan.FromDays(8);

    private IDataProtector Protector => dataProtection.CreateProtector("Metashare.ContributionCheckpoint.v1");

    public async Task<ApiSubmissionPage> ListAsync(Actor actor, string? status, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var size = Limit(limit);
        if (!string.IsNullOrEmpty(status) && !SubmissionStatuses.IsKnown(status))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_request", "Correct the list parameters.",
                [new FieldError("status", "invalid_status", "Filter by pending, approved, rejected, withdrawn, or closed.")]);
        }
        long startSeq;
        DateTimeOffset issued;
        (DateTimeOffset, Guid)? after = null;
        if (cursor is null)
        {
            startSeq = await MaxSeqAsync(cancellationToken);
            issued = clock.GetUtcNow();
        }
        else
        {
            var parts = await ReadAsync(actor, cursor, "ls", 6, cancellationToken);
            if (parts[0] != (status ?? ""))
            {
                throw InvalidCursor();
            }
            startSeq = long.Parse(parts[1], CultureInfo.InvariantCulture);
            issued = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(parts[2], CultureInfo.InvariantCulture));
            after = (DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(parts[3], CultureInfo.InvariantCulture)).AddTicks(long.Parse(parts[4], CultureInfo.InvariantCulture)),
                Guid.Parse(parts[5]));
        }
        var list = await contributions.ListOwnAsync(actor, string.IsNullOrEmpty(status) ? null : status, cancellationToken, after, size + 1);
        var page = list.Items.Take(size).ToList();
        var items = await views.SummariesAsync(actor, page, cancellationToken);
        if (list.Items.Count > size)
        {
            var last = page[^1];
            var ms = last.SubmittedAt.ToUnixTimeMilliseconds();
            var ticks = (last.SubmittedAt - DateTimeOffset.FromUnixTimeMilliseconds(ms)).Ticks;
            var next = Issue(actor, "ls", [status ?? "", Text(startSeq), Text(issued.ToUnixTimeMilliseconds()), Text(ms), Text(ticks), last.Id.ToString("N")]);
            return new ApiSubmissionPage(items, next, null);
        }
        return new ApiSubmissionPage(items, null, Issue(actor, "cp", [Text(startSeq), Text(issued.ToUnixTimeMilliseconds())]));
    }

    public async Task<ApiSubmissionChangePage> ChangesAsync(Actor actor, string? checkpoint, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var size = Limit(limit);
        long from;
        long to;
        DateTimeOffset issued;
        Guid? after = null;
        if (cursor is not null)
        {
            var parts = await ReadAsync(actor, cursor, "cc", 4, cancellationToken);
            from = long.Parse(parts[0], CultureInfo.InvariantCulture);
            to = long.Parse(parts[1], CultureInfo.InvariantCulture);
            issued = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(parts[2], CultureInfo.InvariantCulture));
            after = Guid.Parse(parts[3]);
        }
        else if (checkpoint is not null)
        {
            var parts = await ReadAsync(actor, checkpoint, "cp", 2, cancellationToken);
            from = long.Parse(parts[0], CultureInfo.InvariantCulture);
            to = await MaxSeqAsync(cancellationToken);
            issued = clock.GetUtcNow();
        }
        else
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_cursor",
                "Send the checkpoint from the last page of GET /submissions, or the cursor of the previous page.");
        }

        var memberId = actor.MemberId;
        var query = db.Set<SubmissionEventEntity>().AsNoTracking().Where(e => e.MemberId == memberId && e.Seq > from && e.Seq <= to);
        var changed = (await query.Select(e => e.SubmissionId).Distinct().ToListAsync(cancellationToken))
            .Order().Where(id => after is null || id.CompareTo(after.Value) > 0).Take(size + 1).ToList();
        var pageIds = changed.Take(size).ToList();
        var events = await query.Where(e => pageIds.Contains(e.SubmissionId)).OrderBy(e => e.Seq).ToListAsync(cancellationToken);
        var current = (await contributions.ListOwnAsync(actor, null, cancellationToken, limit: MaxLimit, ids: pageIds)).Items;
        var summaries = (await views.SummariesAsync(actor, current, cancellationToken)).ToDictionary(s => s.Id);

        var items = new List<ApiSubmissionChange>();
        foreach (var id in pageIds)
        {
            var summary = summaries.GetValueOrDefault(id);
            var own = events.Where(e => e.SubmissionId == id).ToList();
            Dictionary<Guid, ApiComment> thread = [];
            if (summary is not null && own.Any(e => e.CommentId is not null))
            {
                thread = (await comments.ListAsync(actor, id, asReviewer: false, cancellationToken)).Items.ToDictionary(c => c.Id, ContributionApiViews.CommentOf);
            }
            items.Add(new ApiSubmissionChange(id, summary, [.. own.Select(e => new ApiSubmissionEvent(
                e.Kind,
                e.At,
                e.Revision,
                e.CommentId is { } commentId ? thread.GetValueOrDefault(commentId) : null,
                e.Kind is SubmissionEventKinds.Approved or SubmissionEventKinds.Rejected ? summary?.Decision : null))]));
        }
        return changed.Count > size
            ? new ApiSubmissionChangePage(items, Issue(actor, "cc", [Text(from), Text(to), Text(issued.ToUnixTimeMilliseconds()), pageIds[^1].ToString("N")]), null)
            // The checkpoint ages from the moment its journal position was read, on the first page of this run. A later
            // time would let it outlive the journal entries behind that position.
            : new ApiSubmissionChangePage(items, null, Issue(actor, "cp", [Text(to), Text(issued.ToUnixTimeMilliseconds())]));
    }

    /// <summary>Removes journal entries no checkpoint can reach any more.</summary>
    public static Task<int> PruneAsync(MetashareDbContext db, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.Set<SubmissionEventEntity>().Where(e => e.At < now - JournalRetention).ExecuteDeleteAsync(cancellationToken);

    private async Task<long> MaxSeqAsync(CancellationToken cancellationToken) =>
        await db.Set<SubmissionEventEntity>().MaxAsync(e => (long?)e.Seq, cancellationToken) ?? 0;

    public static int Limit(int? limit) => limit switch
    {
        null => DefaultLimit,
        < 1 or > MaxLimit => throw new MetashareException(ErrorKind.BadRequest, "invalid_request", $"Choose a limit from 1 to {MaxLimit}."),
        { } value => value,
    };

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private string Issue(Actor actor, string kind, IReadOnlyList<string> values) =>
        (kind == "cp" ? "cp1." : kind == "cc" ? "cc1." : "ls1.") + Protector.Protect($"{kind}|{actor.MemberId:N}|{string.Join('|', values)}");

    /// <summary>Reads a checkpoint or cursor of this member and kind, and refuses it once expired.</summary>
    private async Task<string[]> ReadAsync(Actor actor, string token, string kind, int count, CancellationToken cancellationToken)
    {
        var prefix = kind + "1.";
        if (token.Length > 2000 || !token.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw InvalidCursor();
        }
        string payload;
        try
        {
            payload = Protector.Unprotect(token[prefix.Length..]);
        }
        catch (CryptographicException)
        {
            throw InvalidCursor();
        }
        var parts = payload.Split('|');
        if (parts.Length != count + 2 || parts[0] != kind || parts[1] != actor.MemberId.ToString("N"))
        {
            throw InvalidCursor();
        }
        var values = parts[2..];
        // The issue time is the second value of a checkpoint and the third of a cursor.
        var issuedText = kind switch { "cp" => values[1], "ls" => values[2], _ => values[2] };
        var issued = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(issuedText, CultureInfo.InvariantCulture));
        var restored = await db.Set<SetupStateEntity>().AsNoTracking().Select(s => s.LastRestoredAt).FirstOrDefaultAsync(cancellationToken);
        if (clock.GetUtcNow() - issued > CheckpointLifetime || (restored is { } at && issued < at))
        {
            throw new MetashareException(ErrorKind.Gone, "checkpoint_expired",
                "This checkpoint has expired. List your submissions again to get a new checkpoint.");
        }
        return values;
    }

    private static MetashareException InvalidCursor() =>
        new(ErrorKind.BadRequest, "invalid_cursor", "This cursor or checkpoint was not issued to you by this share. List your submissions again.");
}
