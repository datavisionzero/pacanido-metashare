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
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Metashare.Server.Features.Contributions;
using Metashare.Server.Features.History;
using Metashare.Server.Features.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.Merges;

/// <summary>The reviewer's choices as sent by a client; see <see cref="DuplicateMergeChoices"/>.</summary>
public sealed record MergeChoicesInput(
    Dictionary<string, string>? Fields = null,
    bool? KeepOtherNameAsAlternative = null,
    Dictionary<string, List<string>>? Keep = null)
{
    public DuplicateMergeChoices ToChoices() => new(
        Fields,
        KeepOtherNameAsAlternative,
        Keep?.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal));
}

/// <summary>A merge preview or confirmation. The confirmation adds the written reason and the token of the preview it confirms.</summary>
public sealed record MergeRequest(string? SurvivorId, string? RetiredId, MergeChoicesInput? Choices = null, string? Reason = null, string? PreviewToken = null);

/// <summary>One of the two records: its revision, primary label, published file versions, and whether a submission locks it.</summary>
public sealed record MergeSideView(string Id, int Revision, string Label, int Versions, bool Locked);

/// <summary>The published file versions of both videos and the limit their sum must respect.</summary>
public sealed record MergeVersionsView(int Survivor, int Retired, int Total, int Limit);

/// <summary>The records whose links to the retired record will point to the survivor: the count and up to 50 IDs.</summary>
public sealed record MergeIncomingView(int Count, IReadOnlyList<string> RecordIds);

/// <summary>
/// The merge preview: both records, the plan per field and relationship, the merged document, the choices still
/// needed, every blocking error, warnings, the version count of videos, the repointed records, the open submissions
/// that will close because they target the retired record, and a token when the merge can be confirmed.
/// </summary>
public sealed record MergePreview(
    string Type,
    MergeSideView Survivor,
    MergeSideView Retired,
    IReadOnlyList<DuplicateMergeField> Fields,
    JsonObject Result,
    IReadOnlyList<DuplicateMergeIssue> Unresolved,
    IReadOnlyList<PreviewIssue> Errors,
    IReadOnlyList<PreviewIssue> Warnings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MergeVersionsView? Versions,
    MergeIncomingView Incoming,
    int ClosingSubmissions,
    string? PreviewToken);

/// <summary>The completed merge.</summary>
public sealed record MergeResult(
    Guid MergeId,
    string SurvivorId,
    string RetiredId,
    int SurvivorRevision,
    IReadOnlyList<string> RepointedRecordIds,
    int MovedVersions,
    IReadOnlyList<Guid> ClosedSubmissionIds);

/// <summary>A merge as the history shows it to Moderators and Administrators; <c>details</c> is null after 30 days.</summary>
public sealed record MergeView(
    Guid Id,
    string Type,
    string SurvivorId,
    string RetiredId,
    string CurrentId,
    MemberRef? MergedBy,
    DateTimeOffset MergedAt,
    string Reason,
    int SurvivorRevision,
    JsonObject? Details);

public sealed record MergeList(IReadOnlyList<MergeView> Items, int Total);

/// <summary>What a later feature needs to know about a completed merge, inside its transaction.</summary>
public sealed record RecordMergeContext(Guid MergeId, RecordType Type, string SurvivorId, string RetiredId, Guid ActingMemberId, string Reason);

/// <summary>
/// Runs inside the merge transaction after the catalog rows moved, so another feature can move what it owns: the image
/// strand moves image uses of the retired record to the survivor (combining galleries within their limit as the
/// reviewer chose), and the archival strand closes archival requests that target the retired record if they are not
/// submissions. A handler that throws rolls back the whole merge.
/// </summary>
public interface IRecordMergeHandler
{
    Task OnMergedAsync(RecordMergeContext merge, CancellationToken cancellationToken);
}

/// <summary>
/// Merges two published records of the same type (vision: merging published duplicates), a direct moderation action
/// of Moderators and Administrators with a written reason. The preview and the confirmation run the same steps in one
/// transaction; the preview rolls back. In PostgreSQL the merge locks the member row, the open submissions that target
/// the retired record, and the rows of both records and every record linking to the retired one in ID order, then
/// rechecks both revisions and the record locks, so a change after the preview, an open submission that edits either
/// record, or a competing merge rejects it. The retired record keeps its row with state <c>retired</c>, its ID resolves
/// to the survivor, and its names, links, and external ID claims leave the indexes. File versions move to the survivor
/// with their associations, confirmations, reports, and blocks within the 100-version limit; claims of IDs the
/// survivor keeps move with them; and every incoming link is repointed through the regular publication path, which
/// validates the final set, enforces the 300-link cap, and writes revisions of kind <c>merge</c>.
/// </summary>
public sealed class MergeService(
    MetashareDbContext db,
    TimeProvider clock,
    MemberWriteGuard guard,
    RecordLockService locks,
    ProposalEvaluator evaluator,
    PublicationService publication,
    HashModeration.HashGuard hashes,
    SubmissionCloser closer,
    HistoryTimers timers,
    Archive.DirectModeration moderation,
    INotifier notifier,
    IEnumerable<IRecordMergeHandler> handlers,
    IDataProtectionProvider dataProtection,
    MemberReferences members)
{
    public const string Outdated = "merge_outdated";
    public const string ChoicesRequired = "merge_choices_required";
    public const string TypeMismatch = "type_mismatch";
    public const string VersionLimit = "version_limit_reached";
    /// <summary>A warning: an incoming record links to both merged records in one list, and the two links become one.</summary>
    public const string LinksCombined = "links_combined";
    /// <summary>The audit action of a merge: it is a direct moderation action.</summary>
    public const string AuditAction = Archive.ModerationActions.MergeDuplicates;

    private static readonly Permission[] Permissions = [Permission.ModerateCatalog];

    private IDataProtector Protector => dataProtection.CreateProtector("Metashare.MergeToken.v1");

    /// <summary>
    /// The preview runs every step of the merge in one transaction under the same locks and rolls it back, so it shows
    /// exactly what the confirmation would do. It writes no audit entry.
    /// </summary>
    public async Task<MergePreview> PreviewAsync(Actor actor, MergeRequest request, CancellationToken cancellationToken)
    {
        Archive.DirectModeration.RequireModerator(actor);
        var (survivorId, retiredId) = Validate(request);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var (current, member) = await guard.LockAsync(actor, Permissions, cancellationToken);
        var run = await RunLockedAsync(current, member.Role, survivorId, retiredId, request, null, commit: false, cancellationToken);
        await transaction.RollbackAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return run.Preview;
    }

    /// <summary>
    /// Confirms a merge as a direct moderation action (<see cref="Archive.ModerationActions.MergeDuplicates"/>): the
    /// shared mechanism checks the permission and the written reason, locks the acting member, runs the merge in its
    /// transaction, and writes the audit entry with the reason, whatever the setting for direct publication says.
    /// </summary>
    public Task<MergeResult> MergeAsync(Actor actor, MergeRequest request, CancellationToken cancellationToken)
    {
        Archive.DirectModeration.RequireModerator(actor);
        var (survivorId, retiredId) = Validate(request);
        return moderation.RunAsync(actor, AuditAction, request.Reason, "record", survivorId, async context =>
        {
            var result = (await RunLockedAsync(context.Actor, context.Role, survivorId, retiredId, request, context.Reason, commit: true, cancellationToken)).Result!;
            return new Archive.ModerationOutcome<MergeResult>(result, new
            {
                mergeId = result.MergeId,
                survivorId,
                retiredId,
                survivorRevision = result.SurvivorRevision,
                repointed = result.RepointedRecordIds.Count,
                movedVersions = result.MovedVersions,
                closedSubmissions = result.ClosedSubmissionIds.Count,
            });
        }, cancellationToken);
    }

    public async Task<MergeList> ListAsync(Actor actor, string? recordId, CancellationToken cancellationToken, int page = 1)
    {
        actor.Require(Permission.ModerateCatalog);
        var query = db.Set<RecordMergeEntity>().AsNoTracking();
        if (!string.IsNullOrEmpty(recordId))
        {
            query = query.Where(m => m.SurvivorId == recordId || m.RetiredId == recordId || m.CurrentId == recordId);
        }
        var total = await query.CountAsync(cancellationToken);
        var merges = await query.OrderByDescending(m => m.MergedAt).ThenByDescending(m => m.Id).Batch(page).ToListAsync(cancellationToken);
        return new MergeList(await ViewsAsync(merges, cancellationToken), total);
    }

    public async Task<MergeView> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        actor.Require(Permission.ModerateCatalog);
        var merge = await db.Set<RecordMergeEntity>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, cancellationToken)
            ?? throw MetashareException.NotFound("merge_not_found", "This merge does not exist.");
        return (await ViewsAsync([merge], cancellationToken))[0];
    }

    private sealed record Run(MergePreview Preview, MergeResult? Result);

    /// <summary>
    /// The merge inside the caller's transaction, after the acting member's row is locked. With <paramref name="commit"/>
    /// false it only computes the preview; the caller rolls back.
    /// </summary>
    private async Task<Run> RunLockedAsync(
        Actor current, Role role, string survivorId, string retiredId, MergeRequest request, string? reason, bool commit, CancellationToken cancellationToken)
    {
        var choices = (request.Choices ?? new MergeChoicesInput()).ToChoices();
        var now = clock.GetUtcNow();

        // Lock order: member row, open submissions that target the retired record, record rows in ID order.
        var targeting = await TargetingSubmissionsAsync(retiredId, cancellationToken);
        if (targeting.Count > 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM submissions WHERE id = ANY({targeting.Order().ToArray()}) ORDER BY id FOR UPDATE", cancellationToken);
        }
        var incomingBefore = await IncomingAsync(survivorId, retiredId, cancellationToken);
        await locks.LockRowsAsync([survivorId, retiredId, .. incomingBefore], cancellationToken);
        // Holding the retired row FOR UPDATE, no new link to it can commit; one that committed before the lock needs a retry.
        var incoming = await IncomingAsync(survivorId, retiredId, cancellationToken);
        if (incoming.Except(incomingBefore, StringComparer.Ordinal).Any())
        {
            throw OutdatedError("Another record linked the retired record in the meantime. Preview the merge again.");
        }

        var survivor = await db.Set<RecordEntity>().SingleOrDefaultAsync(r => r.Id == survivorId, cancellationToken);
        var retired = await db.Set<RecordEntity>().SingleOrDefaultAsync(r => r.Id == retiredId, cancellationToken);
        RequirePublished(survivor, survivorId);
        RequirePublished(retired, retiredId);
        if (survivor!.Type != retired!.Type)
        {
            throw new MetashareException(ErrorKind.Validation, TypeMismatch, "Only two records of the same type can be merged.");
        }
        var type = RecordTypes.Parse(survivor.Type);
        var errors = new List<PreviewIssue>();
        var warnings = new List<PreviewIssue>();

        // A merge respects existing record locks (vision 701): an open submission that changes either record, or a
        // record whose links the merge would rewrite, blocks it until that submission is decided. The record rows are
        // locked FOR UPDATE above, so no submission can take a lock on them until this transaction ends.
        var locked = (await db.Set<RecordLockEntity>().AsNoTracking()
            .Where(l => l.RecordId == survivorId || l.RecordId == retiredId || incoming.Contains(l.RecordId)).Select(l => l.RecordId).ToListAsync(cancellationToken))
            .Order(StringComparer.Ordinal).ToList();
        if (locked.Count > 0)
        {
            if (commit)
            {
                throw RecordLockService.Locked([.. locked]);
            }
            var lockedLabels = (await db.Set<RecordEntity>().AsNoTracking().Where(r => locked.Contains(r.Id)).Select(r => new { r.Id, r.Type, r.Document }).ToListAsync(cancellationToken))
                .ToDictionary(r => r.Id, r => Text(JsonNode.Parse(r.Document)![RecordTypes.Parse(r.Type).PrimaryField()]), StringComparer.Ordinal);
            var retiredName = lockedLabels.GetValueOrDefault(retiredId) ?? Text(JsonNode.Parse(retired.Document)![type.PrimaryField()]);
            errors.AddRange(locked.Select(id => new PreviewIssue(ProposalEvaluator.RecordLocked, id == survivorId || id == retiredId
                ? "An open submission is changing this record. Merge it after that submission is decided."
                : $"An open submission is changing {lockedLabels.GetValueOrDefault(id, id)} ({id}), which links to {retiredName} ({retiredId}). The merge would rewrite that link, so merge after that submission is decided.", id)));
        }

        var survivorDocument = JsonNode.Parse(survivor.Document)!.AsObject();
        var retiredDocument = JsonNode.Parse(retired.Document)!.AsObject();
        var survivorLabel = Text(survivorDocument[type.PrimaryField()]);
        var retiredLabel = Text(retiredDocument[type.PrimaryField()]);

        // A link between the two records would become a self-link of the survivor (vision 96): the merge is refused,
        // never applied without that link, so every relationship either transfers or nothing changes.
        var selfLinks = SelfLinks(type, (survivorId, survivorLabel, survivorDocument), (retiredId, retiredLabel, retiredDocument));
        if (selfLinks.Count > 0)
        {
            if (commit)
            {
                var first = selfLinks[0];
                throw new MetashareException(ErrorKind.Conflict, ReferenceRules.SelfLink, first.Message)
                {
                    Details = new Dictionary<string, object?> { ["recordId"] = first.Ref, ["field"] = first.Field },
                };
            }
            errors.AddRange(selfLinks);
        }
        // Two uses of one stored file are one picture: the gallery lists it once, and the same cover is no conflict.
        var uses = ImageIds.Of(type, survivorDocument).Concat(ImageIds.Of(type, retiredDocument)).Select(i => i.ImageId).Distinct(StringComparer.Ordinal).ToArray();
        var imageFiles = uses.Length == 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : await db.Set<Images.ImageUseEntity>().AsNoTracking().Where(u => uses.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FileSha256, StringComparer.Ordinal, cancellationToken);
        var plan = DuplicateMerge.Plan(type, survivorId, survivorDocument, retiredId, retiredDocument, choices, imageFiles);

        // File versions: both videos together must stay within the limit, counted under the row locks.
        MergeVersionsView? versionView = null;
        var survivorVersions = Array.Empty<string>();
        var retiredVersions = Array.Empty<string>();
        if (type == RecordType.Video)
        {
            var live = await db.Set<HashAssociationEntity>().AsNoTracking()
                .Where(a => (a.VideoId == survivorId || a.VideoId == retiredId) && a.State == AssociationStates.Live)
                .Select(a => new { a.VideoId, a.VersionId }).ToListAsync(cancellationToken);
            survivorVersions = [.. live.Where(a => a.VideoId == survivorId).Select(a => a.VersionId).Order(StringComparer.Ordinal)];
            retiredVersions = [.. live.Where(a => a.VideoId == retiredId).Select(a => a.VersionId).Order(StringComparer.Ordinal)];
            versionView = new MergeVersionsView(survivorVersions.Length, retiredVersions.Length, survivorVersions.Length + retiredVersions.Length, CatalogLimits.MaxVersionsPerVideo);
            if (!Core.Catalog.VersionLimit.Fits(survivorVersions.Length, retiredVersions.Length, 0))
            {
                errors.Add(new PreviewIssue(VersionLimit,
                    $"Together both videos have {versionView.Total} file versions, more than the limit of {CatalogLimits.MaxVersionsPerVideo}. Nothing would be truncated, so the merge cannot be applied.",
                    survivorId, "versions"));
            }
        }

        // The rest runs inside the transaction for the preview as well, and the preview rolls it back: the retired record
        // leaves the indexes first, so the survivor can take its names and external IDs.
        retired.State = RecordStates.Retired;
        retired.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await db.Set<RecordNameEntity>().Where(n => n.RecordId == retiredId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<RecordLinkEntity>().Where(l => l.RecordId == retiredId).ExecuteDeleteAsync(cancellationToken);
        await db.Set<Profiles.ExternalIdClaimEntity>().Where(c => c.RecordId == retiredId).ExecuteDeleteAsync(cancellationToken);

        var map = new Dictionary<string, string>(StringComparer.Ordinal) { [retiredId] = survivorId };
        var incomingRecords = await db.Set<RecordEntity>().Where(r => incoming.Contains(r.Id)).ToListAsync(cancellationToken);
        var items = new List<ProposalItem>();
        var survivorChanged = !JsonNode.DeepEquals(plan.Merged, survivorDocument);
        if (survivorChanged)
        {
            items.Add(new ProposalItem(survivorId, type, ProposalAction.Edit, survivor.Revision, plan.Merged));
        }
        var incomingLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in incomingRecords.OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            var recordType = RecordTypes.Parse(record.Type);
            var document = JsonNode.Parse(record.Document)!.AsObject();
            var label = Text(document[recordType.PrimaryField()]);
            incomingLabels[record.Id] = label;
            warnings.AddRange(CombinedLinks(recordType, record.Id, label, document, map, survivorLabel));
            if (record.State == RecordStates.Published)
            {
                items.Add(new ProposalItem(record.Id, recordType, ProposalAction.Edit, record.Revision, Repoint(recordType, record.Document, map)));
            }
        }
        EvaluatedProposal? evaluation = null;
        if (items.Count > 0)
        {
            evaluation = await evaluator.EvaluateAsync(items, ProposalOutcomes.PublishNow, new EvaluationOptions(MergeRewrite: true), cancellationToken);
            // The evaluator judges the documents the merge would publish; the preview says which change of the merge
            // causes each refusal. A lock is reported once, above.
            foreach (var issue in evaluation.Errors)
            {
                if (issue.Code == ProposalEvaluator.RecordLocked && issue.Ref is not null && locked.Contains(issue.Ref))
                {
                    continue;
                }
                errors.Add(issue.Ref == survivorId
                    ? issue with { Message = $"After the merge, {survivorLabel} would be refused: {issue.Message}" }
                    : issue.Ref is not null && incomingLabels.TryGetValue(issue.Ref, out var label)
                        ? issue with { Message = $"After the merge, {label} would link to {survivorLabel} in place of {retiredLabel} and would be refused: {issue.Message}" }
                        : issue);
            }
            warnings.AddRange(evaluation.Warnings.Where(w => w.Code != ProposalEvaluator.ReferenceMerged));
        }

        var digest = Digest(survivor, retired, plan, survivorVersions, retiredVersions, incoming, choices);
        var preview = new MergePreview(
            type.ToWire(),
            new MergeSideView(survivorId, survivor.Revision, Text(survivorDocument[type.PrimaryField()]), survivorVersions.Length, locked.Contains(survivorId)),
            new MergeSideView(retiredId, retired.Revision, Text(retiredDocument[type.PrimaryField()]), retiredVersions.Length, locked.Contains(retiredId)),
            plan.Fields,
            plan.Merged,
            plan.Unresolved,
            errors,
            warnings,
            versionView,
            new MergeIncomingView(incoming.Count, [.. incoming.Take(50)]),
            targeting.Count,
            plan.IsResolved && errors.Count == 0 ? Protector.Protect(Payload(survivorId, retiredId, current.MemberId, digest)) : null);

        if (!commit)
        {
            return new Run(preview, null);
        }

        if (!plan.IsResolved)
        {
            throw new MetashareException(ErrorKind.Conflict, ChoicesRequired, "Some values of both records conflict. Choose which value to keep for each, then preview again.")
            {
                Details = new Dictionary<string, object?> { ["unresolved"] = plan.Unresolved },
            };
        }
        if (errors.Any(e => e.Code == VersionLimit))
        {
            throw new MetashareException(ErrorKind.Conflict, VersionLimit, errors.First(e => e.Code == VersionLimit).Message)
            {
                Details = new Dictionary<string, object?> { ["recordId"] = survivorId, ["total"] = versionView!.Total, ["limit"] = versionView.Limit },
            };
        }
        evaluation?.ThrowIfInvalid();
        var expected = ReadToken(request.PreviewToken, Payload(survivorId, retiredId, current.MemberId, ""));
        if (expected is null || expected != digest)
        {
            throw OutdatedError("One of the records changed since the preview. Compare them again and confirm the merge.");
        }

        // File versions move first, so the size check of the publication sees the complete survivor.
        var moved = await MoveVersionsAsync(survivorId, retiredId, now, cancellationToken);
        var revisionOf = new Dictionary<string, int>(StringComparer.Ordinal) { [survivorId] = survivor.Revision };
        if (items.Count > 0)
        {
            await publication.PublishAsync(items, ProposalOutcomes.PublishNow, new PublicationAttribution(RevisionKinds.Merge, current.MemberId, AuthorRole: role),
                null, cancellationToken, new EvaluationOptions(MergeRewrite: true));
            db.ChangeTracker.Clear();
            var published = items.Select(i => i.Ref).ToArray();
            foreach (var row in await db.Set<RecordEntity>().AsNoTracking().Where(r => published.Contains(r.Id)).Select(r => new { r.Id, r.Revision }).ToListAsync(cancellationToken))
            {
                revisionOf[row.Id] = row.Revision;
            }
        }
        else if (moved.Count > 0)
        {
            await publication.CheckVideoSizesAsync([survivorId], null, cancellationToken);
        }

        // Archived records keep their links: they are repointed without the publication path, with a revision of their own.
        var archived = incomingRecords.Where(r => r.State == RecordStates.Archived).Select(r => r.Id).ToArray();
        await RepointArchivedAsync(archived, map, current.MemberId, now, cancellationToken);

        // A suggested correction of a match report that names the retired video now names the survivor.
        await db.Set<HashModeration.HashReportEntity>().Where(r => r.SuggestedVideoId == retiredId)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.SuggestedVideoId, survivorId), cancellationToken);

        // Open submissions that target the retired record itself (such as archival requests) close; they never become
        // requests about the survivor. Submissions that only link to it resolve to the survivor at evaluation.
        var closed = new List<Guid>();
        foreach (var id in (await TargetingSubmissionsAsync(retiredId, cancellationToken)).Order())
        {
            var author = await db.Set<SubmissionEntity>().AsNoTracking().Where(s => s.Id == id).Select(s => new { s.AuthorId, s.CurrentRevision }).SingleAsync(cancellationToken);
            if (await closer.CloseAsync(id, SubmissionStatuses.Closed, CloseReasons.RecordMerged, null, null, cancellationToken))
            {
                closed.Add(id);
                notifier.Notify(author.AuthorId, NotificationKinds.SubmissionClosed, NotificationSubjects.Submission, SubmissionTimers.Subject(id),
                    new { revision = author.CurrentRevision, reason = CloseReasons.RecordMerged, recordId = retiredId, survivorId });
            }
        }

        var merge = new RecordMergeEntity
        {
            Id = Guid.CreateVersion7(now),
            RecordType = type.ToWire(),
            SurvivorId = survivorId,
            RetiredId = retiredId,
            CurrentId = survivorId,
            MergedBy = current.MemberId,
            MergedAt = now,
            Reason = reason!,
            SurvivorRevision = revisionOf[survivorId],
            Details = JsonSerializer.Serialize(new
            {
                survivor = new { id = survivorId, revision = survivor.Revision, document = survivorDocument },
                retired = new { id = retiredId, revision = retired.Revision, document = retiredDocument },
                merged = plan.Merged,
                fields = plan.Fields,
                choices,
                repointed = incoming,
                movedVersions = moved.Select(m => new { from = m.From, to = m.To }),
                closedSubmissions = closed,
            }, EvaluatedProposal.JsonOptions),
        };
        db.Add(merge);
        await db.SaveChangesAsync(cancellationToken);
        // Earlier merges into the retired record now resolve to the survivor, so every redirect needs one lookup.
        await db.Set<RecordMergeEntity>().Where(m => m.CurrentId == retiredId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.CurrentId, survivorId), cancellationToken);
        await timers.ScheduleMergeDetailsExpiryAsync(merge.Id, now, cancellationToken);

        var context = new RecordMergeContext(merge.Id, type, survivorId, retiredId, current.MemberId, reason!);
        foreach (var handler in handlers)
        {
            await handler.OnMergedAsync(context, cancellationToken);
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex, "record_merges_retired_key"))
        {
            throw OutdatedError("This record was merged in the meantime.");
        }
        return new Run(preview, new MergeResult(merge.Id, survivorId, retiredId, merge.SurvivorRevision, incoming, moved.Count, closed));
    }

    /// <summary>Validates the two IDs. The written reason of a confirmation is checked by <see cref="Archive.DirectModeration"/>.</summary>
    private static (string Survivor, string Retired) Validate(MergeRequest request)
    {
        var errors = new FieldErrors();
        var survivor = request.SurvivorId?.Trim();
        var retired = request.RetiredId?.Trim();
        if (!Proposals.IsValidRef(survivor))
        {
            errors.Add("survivorId", "required", "Choose the record to keep.");
        }
        if (!Proposals.IsValidRef(retired))
        {
            errors.Add("retiredId", "required", "Choose the duplicate to merge into it.");
        }
        else if (survivor == retired)
        {
            errors.Add("retiredId", "same_record", "Choose two different records.");
        }
        errors.ThrowIfAny();
        return (survivor!, retired!);
    }

    private static void RequirePublished(RecordEntity? record, string id)
    {
        if (record is null)
        {
            throw CatalogReadService.RecordNotFound();
        }
        if (record.State != RecordStates.Published)
        {
            throw new MetashareException(ErrorKind.Conflict, "record_not_published", $"The record {id} is not published. Only two published records can be merged.")
            {
                Details = new Dictionary<string, object?> { ["recordId"] = id, ["state"] = record.State },
            };
        }
    }

    /// <summary>Records other than the two merged ones that link to the retired record, in ID order.</summary>
    private async Task<List<string>> IncomingAsync(string survivorId, string retiredId, CancellationToken cancellationToken) =>
        await db.Set<RecordLinkEntity>().AsNoTracking()
            .Where(l => l.TargetId == retiredId && l.RecordId != survivorId && l.RecordId != retiredId)
            .Select(l => l.RecordId).Distinct().OrderBy(id => id).ToListAsync(cancellationToken);

    /// <summary>Open submissions whose current revision has an item for the retired record itself.</summary>
    private async Task<List<Guid>> TargetingSubmissionsAsync(string retiredId, CancellationToken cancellationToken)
    {
        var pattern = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["ref"] = retiredId }) }.ToJsonString();
        return [.. await db.QueryAsync("""
            SELECT s.id FROM submissions s
            JOIN submission_revisions sr ON sr.submission_id = s.id AND sr.revision = s.current_revision
            WHERE s.status = 'pending' AND sr.proposal @> @pattern::jsonb
            ORDER BY s.id
            """, r => r.GetGuid(0), cancellationToken, RawSql.Param("pattern", pattern))];
    }

    /// <summary>
    /// The links from either merged record to the other through a field that targets their own type (a category's
    /// parent). Merged into one record, each would link to itself.
    /// </summary>
    private static List<PreviewIssue> SelfLinks(RecordType type, (string Id, string Label, JsonObject Document) survivor, (string Id, string Label, JsonObject Document) retired)
    {
        var issues = new List<PreviewIssue>();
        foreach (var spec in RecordFields.For(type).Where(f => f.IsReference && f.Target == type))
        {
            foreach (var (holder, target) in new[] { (survivor, retired), (retired, survivor) })
            {
                if (LinkTargets(spec, holder.Document[spec.Name]).Contains(target.Id))
                {
                    var role = spec.Name == "parentId" ? "parent category" : $"link in {spec.Name}";
                    issues.Add(new PreviewIssue(ReferenceRules.SelfLink,
                        $"{holder.Label} has {target.Label} as its {role}. As one record it would link to itself, so the merge is refused. Remove that link from {holder.Label} first, then compare the records again.",
                        holder.Id, spec.Name));
                }
            }
        }
        return issues;
    }

    private static IEnumerable<string> LinkTargets(FieldSpec spec, JsonNode? value) => value switch
    {
        JsonValue single when single.TryGetValue<string>(out var id) => [id],
        JsonArray list => list.Select(n => spec.Kind == FieldKind.Credits ? Text(n?["personId"]) : Text(n)).Where(id => id.Length > 0),
        _ => [],
    };

    /// <summary>
    /// Warnings for an incoming record that links to both merged records in one list: after the merge the two links
    /// are one link to the survivor (vision 707: without duplicating identical links). Distinct credit roles stay.
    /// </summary>
    private static IEnumerable<PreviewIssue> CombinedLinks(RecordType type, string id, string label, JsonObject document, IReadOnlyDictionary<string, string> map, string survivorLabel)
    {
        var rewritten = RecordLinks.Rewrite(type, document, map);
        var combined = RecordLinks.Deduplicate(type, rewritten);
        foreach (var spec in RecordFields.For(type).Where(f => f.Kind is FieldKind.ReferenceList or FieldKind.Credits))
        {
            if ((rewritten[spec.Name] as JsonArray)?.Count > (combined[spec.Name] as JsonArray)?.Count)
            {
                yield return new PreviewIssue(LinksCombined,
                    $"{label} links to both records in {spec.Name}. After the merge it keeps one link to {survivorLabel} for each distinct entry.", id, spec.Name);
            }
        }
    }

    private static JsonObject Repoint(RecordType type, string document, IReadOnlyDictionary<string, string> map) =>
        RecordLinks.Deduplicate(type, RecordLinks.Rewrite(type, JsonNode.Parse(document)!.AsObject(), map));

    /// <summary>
    /// Moves every file version of the retired video, with all its associations, to the survivor. Version IDs stay,
    /// unless the survivor already uses one. Confirmations, reports, and blocks refer to the association rows, which keep
    /// their IDs, so the evidence moves along unchanged. Hash locks serialize this with every other hash writer.
    /// </summary>
    private async Task<List<(string From, string To)>> MoveVersionsAsync(string survivorId, string retiredId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var versions = await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => v.VideoId == retiredId).OrderBy(v => v.Id).ToListAsync(cancellationToken);
        if (versions.Count == 0)
        {
            return [];
        }
        var liveHashes = await db.Set<HashAssociationEntity>().AsNoTracking()
            .Where(a => a.VideoId == retiredId && a.State == AssociationStates.Live).Select(a => a.Hash).ToListAsync(cancellationToken);
        await hashes.LockAsync(liveHashes, cancellationToken);
        var taken = (await db.Set<VideoVersionEntity>().AsNoTracking().Where(v => v.VideoId == survivorId).Select(v => v.Id).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var moved = new List<(string From, string To)>();
        foreach (var version in versions)
        {
            var id = version.Id;
            while (!taken.Add(id))
            {
                id = Secrets.NewId(VersionService.VersionIdLength);
            }
            db.Add(new VideoVersionEntity
            {
                VideoId = survivorId,
                Id = id,
                Label = version.Label,
                FileSize = version.FileSize,
                Width = version.Width,
                Height = version.Height,
                DurationSeconds = version.DurationSeconds,
                State = version.State,
                CreatedBy = version.CreatedBy,
                CreatedAt = version.CreatedAt,
            });
            moved.Add((version.Id, id));
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (from, to) in moved)
        {
            await db.Set<HashAssociationEntity>().Where(a => a.VideoId == retiredId && a.VersionId == from)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.VideoId, survivorId).SetProperty(a => a.VersionId, to), cancellationToken);
        }
        await db.Set<VideoVersionEntity>().Where(v => v.VideoId == retiredId).ExecuteDeleteAsync(cancellationToken);
        _ = now;
        return moved;
    }

    private async Task RepointArchivedAsync(IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> map, Guid actorId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return;
        }
        var records = await db.Set<RecordEntity>().Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
        var expiring = new List<(string, int)>();
        foreach (var record in records)
        {
            var type = RecordTypes.Parse(record.Type);
            var document = RecordDocuments.FromJson(type, Repoint(type, record.Document, map));
            expiring.Add((record.Id, record.Revision));
            record.Revision += 1;
            record.Document = RecordDocuments.Serialize(document);
            record.UpdatedAt = now;
            db.Add(new RecordRevisionEntity
            {
                RecordId = record.Id,
                Revision = record.Revision,
                Document = record.Document,
                Kind = RevisionKinds.Merge,
                AuthorId = actorId,
                PublishedAt = now,
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var record in records)
        {
            // Only the changed links are written: an archived record may keep a link to a record that archive retention
            // deleted since, and rewriting that unchanged row would be refused as a link to a record that is gone.
            await IndexRows.SyncLinksAsync(db, record.Id, RecordDocuments.Deserialize(RecordTypes.Parse(record.Type), record.Document), cancellationToken);
        }
        await timers.ScheduleRevisionExpiryAsync(expiring, cancellationToken);
    }

    private static string Digest(RecordEntity survivor, RecordEntity retired, DuplicateMergePlan plan, string[] survivorVersions, string[] retiredVersions,
        IReadOnlyList<string> incoming, DuplicateMergeChoices choices)
    {
        var json = JsonSerializer.Serialize(new
        {
            survivor = new { survivor.Id, survivor.Revision },
            retired = new { retired.Id, retired.Revision },
            merged = plan.Merged,
            survivorVersions,
            retiredVersions,
            incoming,
            choices = new
            {
                fields = choices.Fields?.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
                choices.KeepOtherNameAsAlternative,
                keep = choices.Keep?.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
            },
        }, EvaluatedProposal.JsonOptions);
        return Secrets.Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static string Payload(string survivorId, string retiredId, Guid memberId, string digest) => $"merge:{survivorId}|{retiredId}|{memberId:N}|{digest}";

    private string? ReadToken(string? token, string prefix)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096)
        {
            return null;
        }
        try
        {
            var payload = Protector.Unprotect(token);
            return payload.StartsWith(prefix, StringComparison.Ordinal) ? payload[prefix.Length..] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static MetashareException OutdatedError(string message) => new(ErrorKind.Conflict, Outdated, message);

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private async Task<IReadOnlyList<MergeView>> ViewsAsync(IReadOnlyList<RecordMergeEntity> merges, CancellationToken cancellationToken)
    {
        var names = await members.LoadAsync(merges.Select(m => m.MergedBy), cancellationToken);
        return
        [
            .. merges.Select(m => new MergeView(m.Id, m.RecordType, m.SurvivorId, m.RetiredId, m.CurrentId,
                names.Of(m.MergedBy),
                m.MergedAt, m.Reason, m.SurvivorRevision,
                m.Details is null ? null : JsonNode.Parse(m.Details)!.AsObject())),
        ];
    }
}
