using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>How a record of a submission changed from one revision to a later one.</summary>
public static class RevisionRecordStatuses
{
    /// <summary>The later revision added the record to the proposal.</summary>
    public const string Added = "added";

    /// <summary>The later revision no longer contains the record.</summary>
    public const string Removed = "removed";

    /// <summary>The record is in both revisions with different values or a different action.</summary>
    public const string Changed = "changed";

    /// <summary>The record is in both revisions with the same values.</summary>
    public const string Unchanged = "unchanged";
}

/// <summary>
/// One record of a revision comparison. <paramref name="Changes"/> compare the earlier proposal with the later one
/// (for an added record, every value it has; for a removed one, none). <paramref name="PreviousAction"/> is set when
/// the action changed, for example from an edit to a reactivation.
/// </summary>
public sealed record RevisionRecordChange(
    string Ref,
    RecordType Type,
    ProposalAction Action,
    string Title,
    string Status,
    IReadOnlyList<FieldChange> Changes,
    ProposalAction? PreviousAction = null);

/// <summary>
/// Compares two revisions of one submission, so reviewers see what the author changed since an earlier revision and
/// not only the latest revision against the published record (vision: reviewers can compare revisions). Documents are
/// compared field by field like the review comparison. The proposal members beside the document compare as the
/// pseudo-fields <c>versions</c>, <c>removedVersions</c>, <c>versionCorrections</c>, and <c>explanation</c>; the base
/// revision is bookkeeping and never shows as a change.
/// </summary>
public static class RevisionComparison
{
    /// <summary>The proposal members compared beside the document fields, in display order.</summary>
    public static readonly IReadOnlyList<string> ProposalMembers = ["versions", "removedVersions", VersionCorrections.Member, "explanation"];

    public static IReadOnlyList<RevisionRecordChange> Compare(IReadOnlyList<ProposalItem> earlier, IReadOnlyList<ProposalItem> later)
    {
        var before = earlier.ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var result = new List<RevisionRecordChange>();
        foreach (var item in later)
        {
            if (!before.TryGetValue(item.Ref, out var old) || old.Type != item.Type)
            {
                result.Add(new RevisionRecordChange(item.Ref, item.Type, item.Action, item.Label, RevisionRecordStatuses.Added, Changes(null, item)));
                continue;
            }
            var changes = Changes(old, item);
            var actionChanged = old.Action != item.Action;
            result.Add(new RevisionRecordChange(
                item.Ref, item.Type, item.Action, item.Label.Length > 0 ? item.Label : old.Label,
                changes.Count > 0 || actionChanged ? RevisionRecordStatuses.Changed : RevisionRecordStatuses.Unchanged,
                changes,
                actionChanged ? old.Action : null));
        }
        var kept = later.Select(i => i.Ref).ToHashSet(StringComparer.Ordinal);
        foreach (var old in earlier.Where(i => !kept.Contains(i.Ref)))
        {
            result.Add(new RevisionRecordChange(old.Ref, old.Type, old.Action, old.Label, RevisionRecordStatuses.Removed, []));
        }
        return result;
    }

    private static List<FieldChange> Changes(ProposalItem? before, ProposalItem after)
    {
        var changes = new List<FieldChange>();
        if (!after.Action.IsStandaloneRequest() && (before is null || !before.Action.IsStandaloneRequest()))
        {
            var left = before is null ? null : RecordDocuments.FromJson(before.Type, before.Document);
            changes.AddRange(RecordComparison.Compare(left, RecordDocuments.FromJson(after.Type, after.Document)));
        }
        var oldExtras = before?.Extras() ?? [];
        var newExtras = after.Extras();
        foreach (var member in ProposalMembers)
        {
            var b = oldExtras[member];
            var a = newExtras[member];
            if (b is null && a is null || JsonNode.DeepEquals(a, b))
            {
                continue;
            }
            var kind = b is null ? ChangeKind.Added : a is null ? ChangeKind.Removed : ChangeKind.Changed;
            changes.Add(new FieldChange(member, kind, b?.DeepClone(), a?.DeepClone()));
        }
        return changes;
    }
}
