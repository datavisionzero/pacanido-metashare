using System.Text.Json.Nodes;

namespace Metashare.Core.Catalog;

/// <summary>
/// The two category levels (vision: links). A category is either top level or the child of one top-level category.
/// The check runs on the final set: the catalog's parent links overridden by the categories of the proposal, so a move
/// or a merge cannot create a third level or a cycle, and related proposals can refer to each other.
/// </summary>
public static class CategoryHierarchy
{
    public const string Cycle = "category_cycle";
    public const string Depth = "category_depth";

    /// <summary>
    /// The category IDs whose parent links the check needs from the catalog: the proposal's categories (for their
    /// children) and the parents they name (for those parents' own parents).
    /// </summary>
    public static IReadOnlyCollection<string> Involved(IEnumerable<ReferencedItem> items)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.Where(i => i.Type == RecordType.Category))
        {
            ids.Add(item.Ref);
            if (Parent(item.Document) is { } parent)
            {
                ids.Add(parent);
            }
        }
        return ids;
    }

    /// <param name="items">The records of the proposal.</param>
    /// <param name="catalogParents">Published parent links as (child, parent) pairs touching <see cref="Involved"/>.</param>
    public static IReadOnlyList<(string Ref, DocumentIssue Issue)> Check(IReadOnlyList<ReferencedItem> items, IEnumerable<(string Child, string Parent)> catalogParents)
    {
        var parents = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (child, parent) in catalogParents)
        {
            parents[child] = parent;
        }
        var proposed = items.Where(i => i.Type == RecordType.Category).ToList();
        foreach (var item in proposed)
        {
            parents[item.Ref] = Parent(item.Document);
        }
        var issues = new List<(string, DocumentIssue)>();
        foreach (var item in proposed)
        {
            var parent = parents[item.Ref];
            if (parent is null || parent == item.Ref)
            {
                // Self-links are reported by the reference rules.
                continue;
            }
            if (InCycle(item.Ref, parents))
            {
                issues.Add((item.Ref, new DocumentIssue(Cycle, "This parent would make the category its own ancestor.", "parentId")));
                continue;
            }
            if (parents.GetValueOrDefault(parent) is not null)
            {
                issues.Add((item.Ref, new DocumentIssue(Depth,
                    "The chosen parent is itself a child category. Categories have two levels: choose a top-level parent.", "parentId")));
                continue;
            }
            if (parents.Any(p => p.Value == item.Ref && p.Key != item.Ref))
            {
                issues.Add((item.Ref, new DocumentIssue(Depth,
                    "This category has child categories, so it must stay at the top level. Move its children first.", "parentId")));
            }
        }
        return issues;
    }

    private static bool InCycle(string start, Dictionary<string, string?> parents)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { start };
        var current = parents.GetValueOrDefault(start);
        while (current is not null)
        {
            if (current == start)
            {
                return true;
            }
            if (!seen.Add(current))
            {
                return false;
            }
            current = parents.GetValueOrDefault(current);
        }
        return false;
    }

    private static string? Parent(JsonObject document) =>
        document["parentId"] is JsonValue value && value.TryGetValue<string>(out var id) && id.Length > 0 ? id : null;
}
