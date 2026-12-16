using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Metashare.Core.Catalog;

/// <summary>Which record's value a merge keeps for a field.</summary>
public static class MergeSides
{
    public const string Survivor = "survivor";
    public const string Retired = "retired";

    public static bool IsKnown(string? side) => side is Survivor or Retired;
}

/// <summary>How the two records relate for one field of a merge preview.</summary>
public static class MergeFieldStatus
{
    /// <summary>Both records hold the same value, or neither holds one.</summary>
    public const string Same = "same";

    /// <summary>Only the surviving record holds a value; it stays.</summary>
    public const string SurvivorOnly = "survivor_only";

    /// <summary>Only the retired record holds a value. By default it fills the empty field; choose the survivor to leave it empty.</summary>
    public const string RetiredOnly = "retired_only";

    /// <summary>Both hold different values. The reviewer must choose one explicitly.</summary>
    public const string Conflict = "conflict";

    /// <summary>A collection: the distinct items of both records, without duplicating identical items.</summary>
    public const string Combined = "combined";

    /// <summary>The primary name or title: the survivor's by default, or the retired record's when chosen.</summary>
    public const string Name = "name";
}

/// <summary>
/// The reviewer's choices for a merge of two published duplicates. <paramref name="Fields"/> maps a field name to
/// <c>survivor</c> or <c>retired</c>. <paramref name="KeepOtherNameAsAlternative"/> keeps the primary name or title that
/// is not chosen as an alternative (people, studios, and videos; default true). <paramref name="Keep"/> names the item
/// keys to keep of a combined collection that exceeds its limit, such as alternative names.
/// </summary>
public sealed record DuplicateMergeChoices(
    IReadOnlyDictionary<string, string>? Fields = null,
    bool? KeepOtherNameAsAlternative = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Keep = null)
{
    public static DuplicateMergeChoices None { get; } = new();
}

/// <summary>
/// One field of the merge preview: both values, the status, the merged result, and the choice that produced it.
/// <c>choiceRequired</c> marks a conflict without a choice. For a collection <c>added</c> lists the items the retired
/// record contributes, <c>dropped</c> the links to either merged record itself (they would point to the survivor, so the
/// merge is refused while they exist), and
/// <c>maxItems</c> and <c>keepRequired</c> report a combined list over its limit.
/// </summary>
public sealed record DuplicateMergeField(
    string Field,
    string Status,
    JsonNode? Survivor,
    JsonNode? Retired,
    JsonNode? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Choice = null,
    bool ChoiceRequired = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Added = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Dropped = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxItems = null,
    bool KeepRequired = false);

/// <summary>A problem with the reviewer's choices, addressed by a path such as <c>choices.fields.description</c>.</summary>
public sealed record DuplicateMergeIssue(string Code, string Message, string Field);

/// <summary>The merged document, the field plan for the preview, and the choices that are still missing or invalid.</summary>
public sealed record DuplicateMergePlan(JsonObject Merged, IReadOnlyList<DuplicateMergeField> Fields, IReadOnlyList<DuplicateMergeIssue> Unresolved)
{
    public bool IsResolved => Unresolved.Count == 0;
}

/// <summary>
/// Plans the merge of two published records of the same type (vision: merging published duplicates). The surviving
/// record keeps its ID. Fields that only the retired record fills are filled from it unless the reviewer keeps the
/// survivor's empty value, different values need an explicit choice, and collections (alternative names, studios,
/// categories, genres, tags, and credits) combine the distinct items of both records without duplicating identical
/// items, so overlapping credit roles of one person appear once and distinct roles stay. A link from either record to
/// the other, or to itself, would become a self-link of the survivor: it is left out of the result and listed as
/// dropped, and the merge service refuses such a merge (vision 96), so it is never applied. A combined list over its limit
/// requires the reviewer to choose the items to keep; nothing is discarded silently. Pure and deterministic, so the
/// preview and the commit compute the same result.
/// </summary>
public static class DuplicateMerge
{
    public const string ChoiceRequired = "choice_required";
    public const string KeepRequired = "keep_required";
    public const string InvalidChoice = "invalid_choice";

    /// <summary>
    /// The plan for merging <paramref name="retired"/> into <paramref name="survivor"/>. <paramref name="imageFiles"/>
    /// gives the stored file of each image use of both records (use ID to file key). Every approved image use has its own
    /// ID (decision record 0017), so two records that show the same picture hold different IDs for it. A use of the
    /// retired record whose file the survivor already shows counts as the survivor's use: the gallery lists the picture
    /// once, and the same cover, portrait, or logo is no conflict.
    /// </summary>
    public static DuplicateMergePlan Plan(
        RecordType type, string survivorId, JsonObject survivor, string retiredId, JsonObject retired, DuplicateMergeChoices? choices,
        IReadOnlyDictionary<string, string>? imageFiles = null)
    {
        choices ??= DuplicateMergeChoices.None;
        retired = SharePictures(type, survivor, retired, imageFiles);
        var issues = new List<DuplicateMergeIssue>();
        var specs = RecordFields.For(type);
        foreach (var (field, side) in choices.Fields ?? new Dictionary<string, string>())
        {
            var spec = specs.FirstOrDefault(s => s.Name == field);
            if (spec is null || spec.IsCollection)
            {
                issues.Add(new DuplicateMergeIssue(InvalidChoice, "Choose a value only for a single-valued field of this record type.", $"choices.fields.{field}"));
            }
            else if (!MergeSides.IsKnown(side))
            {
                issues.Add(new DuplicateMergeIssue(InvalidChoice, "Choose survivor or retired.", $"choices.fields.{field}"));
            }
        }
        foreach (var field in (choices.Keep ?? new Dictionary<string, IReadOnlyList<string>>()).Keys)
        {
            if (specs.FirstOrDefault(s => s.Name == field) is not { IsCollection: true })
            {
                issues.Add(new DuplicateMergeIssue(InvalidChoice, "Choose items to keep only for a list of this record type.", $"choices.keep.{field}"));
            }
        }

        var self = new HashSet<string>([survivorId, retiredId], StringComparer.Ordinal);
        var merged = new JsonObject();
        var fields = new List<DuplicateMergeField>();
        var primary = type.PrimaryField();
        string Choice(string field) => choices.Fields is not null && choices.Fields.TryGetValue(field, out var side) ? side : "";

        // The primary name or title first: the alternatives depend on which one is kept.
        var survivorName = Text(survivor[primary]) ?? "";
        var retiredName = Text(retired[primary]) ?? "";
        var nameChoice = Choice(primary) == MergeSides.Retired ? MergeSides.Retired : MergeSides.Survivor;
        var keptName = nameChoice == MergeSides.Retired ? retiredName : survivorName;
        var otherName = nameChoice == MergeSides.Retired ? survivorName : retiredName;
        var sameName = NameNormalizer.CaseKey(survivorName) == NameNormalizer.CaseKey(retiredName);
        fields.Add(new DuplicateMergeField(primary, sameName ? MergeFieldStatus.Same : MergeFieldStatus.Name,
            survivor[primary]?.DeepClone(), retired[primary]?.DeepClone(), JsonValue.Create(keptName), sameName ? null : nameChoice));
        merged[primary] = keptName;

        foreach (var spec in specs.Where(s => s.Name != primary))
        {
            var left = Meaningful(survivor[spec.Name]);
            var right = Meaningful(retired[spec.Name]);
            if (spec.IsCollection)
            {
                var extra = new List<JsonNode>();
                if (spec.Kind == FieldKind.NameList && (choices.KeepOtherNameAsAlternative ?? true) && !sameName && otherName.Length > 0)
                {
                    extra.Add(JsonValue.Create(otherName)!);
                }
                var plan = Combine(type, spec, left as JsonArray, right as JsonArray, extra, keptName, self, choices, issues);
                if (plan is not null)
                {
                    fields.Add(plan);
                    if (plan.Result is JsonArray { Count: > 0 } result)
                    {
                        merged[spec.Name] = result.DeepClone();
                    }
                }
                continue;
            }

            // A single link to either merged record would become a self-link of the survivor.
            var dropped = new List<string>();
            if (spec.Kind == FieldKind.Reference && spec.Target == type)
            {
                if (Text(left) is { } l && self.Contains(l))
                {
                    dropped.Add(l);
                    left = null;
                }
                if (Text(right) is { } r && self.Contains(r))
                {
                    dropped.Add(r);
                    right = null;
                }
            }
            if (left is null && right is null)
            {
                if (dropped.Count > 0)
                {
                    fields.Add(new DuplicateMergeField(spec.Name, MergeFieldStatus.Same, null, null, null, Dropped: dropped));
                }
                continue;
            }
            var choice = Choice(spec.Name);
            DuplicateMergeField field;
            JsonNode? value;
            if (left is not null && right is not null && JsonNode.DeepEquals(left, right))
            {
                value = left;
                field = new DuplicateMergeField(spec.Name, MergeFieldStatus.Same, left.DeepClone(), right.DeepClone(), left.DeepClone());
            }
            else if (right is null)
            {
                value = left;
                field = new DuplicateMergeField(spec.Name, MergeFieldStatus.SurvivorOnly, left!.DeepClone(), null, left.DeepClone(), MergeSides.Survivor);
            }
            else if (left is null)
            {
                // Filling a missing field from the duplicate is the default; the reviewer can keep it empty.
                var side = choice == MergeSides.Survivor ? MergeSides.Survivor : MergeSides.Retired;
                value = side == MergeSides.Retired ? right : null;
                field = new DuplicateMergeField(spec.Name, MergeFieldStatus.RetiredOnly, null, right.DeepClone(), value?.DeepClone(), side);
            }
            else if (MergeSides.IsKnown(choice))
            {
                value = choice == MergeSides.Retired ? right : left;
                field = new DuplicateMergeField(spec.Name, MergeFieldStatus.Conflict, left.DeepClone(), right.DeepClone(), value.DeepClone(), choice);
            }
            else
            {
                value = left;
                field = new DuplicateMergeField(spec.Name, MergeFieldStatus.Conflict, left.DeepClone(), right.DeepClone(), null, null, ChoiceRequired: true);
                issues.Add(new DuplicateMergeIssue(ChoiceRequired, "Both records hold different values. Choose which one to keep.", $"choices.fields.{spec.Name}"));
            }
            fields.Add(dropped.Count > 0 ? field with { Dropped = dropped } : field);
            if (value is not null)
            {
                merged[spec.Name] = value.DeepClone();
            }
        }
        return new DuplicateMergePlan(Order(type, merged), fields, issues);
    }

    private static DuplicateMergeField? Combine(
        RecordType type,
        FieldSpec spec,
        JsonArray? left,
        JsonArray? right,
        IReadOnlyList<JsonNode> extra,
        string keptName,
        HashSet<string> self,
        DuplicateMergeChoices choices,
        List<DuplicateMergeIssue> issues)
    {
        var schema = MergeSchema.ForRecord(type).For(spec.Name);
        var items = new OrderedDictionary<string, JsonNode>(StringComparer.Ordinal);
        var fromSurvivor = new HashSet<string>(StringComparer.Ordinal);
        var dropped = new List<string>();
        var nameKey = NameNormalizer.CaseKey(keptName);

        bool Excluded(JsonNode node)
        {
            if (spec.Kind == FieldKind.NameList)
            {
                // An alternative equal to the kept primary name would duplicate it.
                return NameNormalizer.CaseKey(Text(node)) == nameKey;
            }
            var target = spec.Kind == FieldKind.Credits ? Text(node["personId"]) : Text(node);
            if (spec.Target == type && target is not null && self.Contains(target))
            {
                dropped.Add(target);
                return true;
            }
            return false;
        }

        foreach (var node in left ?? [])
        {
            if (node is not null && schema.Key!(node) is { } key && !Excluded(node) && items.TryAdd(key, node.DeepClone()))
            {
                fromSurvivor.Add(key);
            }
        }
        var added = new List<string>();
        foreach (var node in (right ?? []).Concat(extra))
        {
            if (node is not null && schema.Key!(node) is { } key && !Excluded(node) && items.TryAdd(key, node.DeepClone()))
            {
                added.Add(key);
            }
        }
        if (left is null && right is null && extra.Count == 0)
        {
            return null;
        }

        var maximum = spec.MaxItems > 0 ? spec.MaxItems : (int?)null;
        var keepRequired = false;
        if (maximum is { } max && items.Count > max)
        {
            if (choices.Keep is not null && choices.Keep.TryGetValue(spec.Name, out var keep))
            {
                var wanted = keep.ToHashSet(StringComparer.Ordinal);
                if (wanted.Any(k => !items.ContainsKey(k)) || wanted.Count > max)
                {
                    issues.Add(new DuplicateMergeIssue(InvalidChoice,
                        $"Choose at most {max} items from the combined list.", $"choices.keep.{spec.Name}"));
                    keepRequired = true;
                }
                else
                {
                    foreach (var key in items.Keys.Where(k => !wanted.Contains(k)).ToList())
                    {
                        items.Remove(key);
                    }
                }
            }
            else
            {
                keepRequired = true;
                issues.Add(new DuplicateMergeIssue(KeepRequired,
                    $"Together both records have {items.Count} items here, more than the limit of {max}. Choose the items to keep.", $"choices.keep.{spec.Name}"));
            }
        }

        var ordered = new JsonArray();
        if (spec.Kind == FieldKind.Credits)
        {
            // Credits are ordered within each role: the survivor's order first, then the retired record's additions.
            foreach (var role in CreditRoles.All)
            {
                foreach (var node in items.Values.Where(n => Text(n["role"]) == role))
                {
                    ordered.Add(node.DeepClone());
                }
            }
        }
        else
        {
            foreach (var node in items.Values)
            {
                ordered.Add(node.DeepClone());
            }
        }
        var status = added.Count == 0 && dropped.Count == 0 && (left?.Count ?? 0) == items.Count ? MergeFieldStatus.Same : MergeFieldStatus.Combined;
        return new DuplicateMergeField(spec.Name, status, left?.DeepClone(), right?.DeepClone(), ordered,
            Added: added.Count > 0 ? added : null, Dropped: dropped.Count > 0 ? dropped : null, MaxItems: maximum, KeepRequired: keepRequired);
    }

    /// <summary>
    /// The retired document with every image use whose stored file the survivor already shows replaced by the
    /// survivor's use of that file, so the plan treats both as one picture. Uses of other files stay as they are.
    /// </summary>
    public static JsonObject SharePictures(RecordType type, JsonObject survivor, JsonObject retired, IReadOnlyDictionary<string, string>? imageFiles)
    {
        if (imageFiles is null || imageFiles.Count == 0)
        {
            return retired;
        }
        var images = RecordFields.For(type).Where(s => s.IsImage).ToList();
        // The survivor's use per file, in field order: its single images first as the schema lists them, then the gallery.
        var survivorUse = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var spec in images)
        {
            foreach (var use in UsesOf(survivor[spec.Name]))
            {
                if (imageFiles.TryGetValue(use, out var file))
                {
                    survivorUse.TryAdd(file, use);
                }
            }
        }
        if (survivorUse.Count == 0)
        {
            return retired;
        }
        string Shared(string use) =>
            imageFiles.TryGetValue(use, out var file) && survivorUse.TryGetValue(file, out var kept) ? kept : use;
        var result = retired.DeepClone().AsObject();
        foreach (var spec in images)
        {
            switch (result[spec.Name])
            {
                case JsonArray list:
                    result[spec.Name] = new JsonArray([.. list.Select(n => Text(n) is { } use ? JsonValue.Create(Shared(use)) : n?.DeepClone())]);
                    break;
                case JsonValue value when Text(value) is { } use:
                    result[spec.Name] = Shared(use);
                    break;
                default:
                    break;
            }
        }
        return result;
    }

    private static IEnumerable<string> UsesOf(JsonNode? node) => node switch
    {
        JsonArray list => list.Select(Text).OfType<string>(),
        JsonValue when Text(node) is { } use => [use],
        _ => [],
    };

    /// <summary>The merged document in schema field order, as stored documents are.</summary>
    private static JsonObject Order(RecordType type, JsonObject merged)
    {
        var ordered = new JsonObject();
        foreach (var spec in RecordFields.For(type))
        {
            if (merged[spec.Name] is { } value)
            {
                ordered[spec.Name] = value.DeepClone();
            }
        }
        return ordered;
    }

    private static JsonNode? Meaningful(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) && text.Length == 0 => null,
        JsonArray { Count: 0 } => null,
        _ => node,
    };

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
}
