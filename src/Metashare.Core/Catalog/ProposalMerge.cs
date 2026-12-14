using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>The merged items of two versions of a draft and the conflicts that still need a decision.</summary>
public sealed record ProposalMergeOutcome(IReadOnlyList<ProposalItem> Items, IReadOnlyList<MergeConflict> Conflicts)
{
    public bool IsClean => Conflicts.Count == 0;
}

/// <summary>
/// Merges concurrent versions of one draft (vision: concurrent edits to the same draft): the client's base items,
/// its local items, and the latest saved items. Records are matched by reference; each document merges with the
/// record rules of <see cref="RecordMerge"/>, and file versions, the duplicate explanation, and the base revision with
/// <see cref="MergeSchema.ProposalItem"/>. A record removed on one side and changed on the other is a record-level
/// conflict (field null). Conflicting values keep the local value until resolved.
/// </summary>
public static class ProposalMerge
{
    public static ProposalMergeOutcome Merge(
        IReadOnlyList<ProposalItem> baseItems, IReadOnlyList<ProposalItem> local, IReadOnlyList<ProposalItem> saved, IReadOnlyList<MergeResolution>? resolutions = null)
    {
        resolutions ??= [];
        var b = baseItems.ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var l = local.ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var s = saved.ToDictionary(i => i.Ref, StringComparer.Ordinal);
        var refs = saved.Select(i => i.Ref).Concat(local.Select(i => i.Ref)).Distinct(StringComparer.Ordinal).ToList();
        var items = new List<ProposalItem>();
        var conflicts = new List<MergeConflict>();

        foreach (var reference in refs)
        {
            b.TryGetValue(reference, out var bi);
            l.TryGetValue(reference, out var li);
            s.TryGetValue(reference, out var si);
            if (li is not null && si is not null && JsonNode.DeepEquals(Proposals.ItemToJson(li), Proposals.ItemToJson(si)))
            {
                items.Add(si);
                continue;
            }
            if (li is null || si is null || li.Type != si.Type || li.Action != si.Action)
            {
                var present = li ?? si!;
                var other = li is null ? si : li;
                var baseline = bi is null ? null : Proposals.ItemToJson(bi);
                var localJson = li is null ? null : Proposals.ItemToJson(li);
                var savedJson = si is null ? null : Proposals.ItemToJson(si);
                if (li is not null && si is not null)
                {
                    // Two different records under one reference: the author picks one.
                    ResolveRecord(reference, MergeConflictKind.BothChanged, baseline, localJson, savedJson, li, si, resolutions, items, conflicts);
                }
                else if (bi is null)
                {
                    items.Add(present);
                }
                else if (JsonNode.DeepEquals(baseline, Proposals.ItemToJson(other!)))
                {
                    // Removed on one side and untouched on the other: stays removed.
                }
                else
                {
                    ResolveRecord(reference, MergeConflictKind.RemovedAndChanged, baseline, localJson, savedJson, li, si, resolutions, items, conflicts);
                }
                continue;
            }

            var mergeBase = MergeBase.Full(bi is not null && bi.Type == li.Type ? bi.Document : []);
            var document = RecordMerge.Merge(li.Type, reference, mergeBase, li.Document, si.Document, resolutions);
            var extras = RecordMerge.MergeObject(MergeSchema.ProposalItem, reference, MergeBase.Full(bi?.Extras() ?? []), li.Extras(), si.Extras(), resolutions);
            conflicts.AddRange(document.Conflicts);
            conflicts.AddRange(extras.Conflicts);
            items.Add((li with { Document = document.Merged }).WithExtras(extras.Merged));
        }
        return new ProposalMergeOutcome(items, conflicts);
    }

    private static void ResolveRecord(
        string reference, MergeConflictKind kind, JsonObject? baseline, JsonObject? localJson, JsonObject? savedJson,
        ProposalItem? local, ProposalItem? saved, IReadOnlyList<MergeResolution> resolutions, List<ProposalItem> items, List<MergeConflict> conflicts)
    {
        var conflict = new MergeConflict(reference, null, null, kind, baseline, localJson, savedJson);
        var resolution = resolutions.FirstOrDefault(r => r.Matches(conflict));
        switch (resolution?.Choice)
        {
            case ResolutionChoice.Current:
                if (saved is not null)
                {
                    items.Add(saved);
                }
                break;
            case ResolutionChoice.Draft:
                if (local is not null)
                {
                    items.Add(local);
                }
                break;
            case ResolutionChoice.Correction:
                if (resolution.Value is JsonObject corrected)
                {
                    var parsed = Proposals.Parse([ProposalItemInputFrom(corrected)]);
                    if (parsed[0].Ref != reference)
                    {
                        throw new MergeCorrectionException("item_mismatch", "A correction must keep the record it resolves.");
                    }
                    items.Add(parsed[0]);
                }
                break;
            default:
                conflicts.Add(conflict);
                if (local is not null)
                {
                    items.Add(local);
                }
                break;
        }
    }

    /// <summary>Reads an item in the wire shape of <see cref="Proposals.ItemToJson"/>.</summary>
    public static ProposalItemInput ProposalItemInputFrom(JsonObject node) => new(
        node["ref"] is JsonValue r && r.TryGetValue<string>(out var reference) ? reference : null,
        node["type"] is JsonValue t && t.TryGetValue<string>(out var type) ? type : null,
        node["action"] is JsonValue a && a.TryGetValue<string>(out var action) ? action : null,
        node["baseRevision"] is JsonValue n && n.TryGetValue<int>(out var revision) ? revision : null,
        node["document"] as JsonObject,
        node["versions"] as JsonArray,
        node["explanation"] is JsonValue e && e.TryGetValue<string>(out var explanation) ? explanation : null);
}
