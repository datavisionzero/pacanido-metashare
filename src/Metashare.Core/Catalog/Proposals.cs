using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Core.Errors;

namespace Metashare.Core.Catalog;

public enum ProposalAction
{
    Create,
    Edit,
}

/// <summary>
/// One record in a proposal (decision record 0002). <paramref name="Ref"/> is the record ID for an edit, or a temporary
/// reference such as <c>new-1</c> for a new record. The document is kept as supplied until validation.
/// </summary>
public sealed record ProposalItem(string Ref, RecordType Type, ProposalAction Action, int? BaseRevision, JsonObject Document)
{
    /// <summary>The trimmed primary label as written, for lists and summaries. Empty when missing.</summary>
    public string Label => Document[Type.PrimaryField()] is JsonValue v && v.TryGetValue<string>(out var text) ? text.Trim() : "";
}

/// <summary>A proposal item as received from a client, before structural checks.</summary>
public sealed record ProposalItemInput(string? Ref, string? Type, string? Action, int? BaseRevision, JsonObject? Document);

/// <summary>
/// Structural rules for proposals in drafts and submissions: item count, references, types, actions, and base
/// revisions. Field rules apply later through <see cref="RecordValidator"/>, because drafts may be incomplete.
/// </summary>
public static partial class Proposals
{
    public const int RefMaxLength = 200;

    public static string ToWire(this ProposalAction action) => action == ProposalAction.Create ? "create" : "edit";

    /// <summary>Whether a value can be a record ID or proposal reference.</summary>
    public static bool IsValidRef(string? value) => value is { Length: > 0 and <= RefMaxLength } && RefPattern().IsMatch(value);

    /// <summary>Checks the structure and returns the items, or throws a validation error with field paths such as <c>items[0].type</c>.</summary>
    public static IReadOnlyList<ProposalItem> Parse(IReadOnlyList<ProposalItemInput?>? items)
    {
        var errors = new FieldErrors();
        if (items is null || items.Count == 0)
        {
            errors.Add("items", "required", "Add at least one record to the proposal.");
            errors.ThrowIfAny();
        }
        if (items!.Count > CatalogLimits.MaxProposalItems)
        {
            errors.Add("items", "too_many_items", $"A proposal can contain at most {CatalogLimits.MaxProposalItems} records.");
            errors.ThrowIfAny();
        }

        var result = new List<ProposalItem>();
        var refs = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            var path = $"items[{i}]";
            var input = items[i];
            if (input is null)
            {
                errors.Add(path, "required", "Remove the empty entry.");
                continue;
            }
            var valid = true;
            var reference = input.Ref?.Trim();
            if (!IsValidRef(reference))
            {
                errors.Add($"{path}.ref", "invalid_ref",
                    "Use a record ID or a temporary reference of letters, digits, dots, colons, hyphens, and underscores.");
                valid = false;
            }
            else if (!refs.Add(reference!))
            {
                errors.Add($"{path}.ref", "duplicate_ref", "Each record can appear only once in a proposal.");
                valid = false;
            }
            if (!RecordTypes.TryParse(input.Type, out var type))
            {
                errors.Add($"{path}.type", "invalid_type", "Choose video, person, studio, category, genre, tag, or source.");
                valid = false;
            }
            ProposalAction action;
            switch (input.Action)
            {
                case "create":
                    action = ProposalAction.Create;
                    if (input.BaseRevision is not null)
                    {
                        errors.Add($"{path}.baseRevision", "not_allowed", "A new record has no base revision.");
                        valid = false;
                    }
                    break;
                case "edit":
                    action = ProposalAction.Edit;
                    if (input.BaseRevision is not { } revision || revision < 1)
                    {
                        errors.Add($"{path}.baseRevision", "required", "An edit needs the revision it started from.");
                        valid = false;
                    }
                    break;
                default:
                    action = default;
                    errors.Add($"{path}.action", "invalid_action", "Choose create or edit.");
                    valid = false;
                    break;
            }
            if (valid)
            {
                result.Add(new ProposalItem(reference!, type, action, input.BaseRevision, (JsonObject)(input.Document?.DeepClone() ?? new JsonObject())));
            }
        }
        errors.ThrowIfAny();
        return result;
    }

    public static JsonObject ToJson(IEnumerable<ProposalItem> items) => new()
    {
        ["items"] = new JsonArray([.. items.Select(ItemToJson)]),
    };

    public static JsonObject ItemToJson(ProposalItem item)
    {
        var node = new JsonObject
        {
            ["ref"] = item.Ref,
            ["type"] = item.Type.ToWire(),
            ["action"] = item.Action.ToWire(),
        };
        if (item.BaseRevision is { } revision)
        {
            node["baseRevision"] = revision;
        }
        node["document"] = item.Document.DeepClone();
        return node;
    }

    /// <summary>Reads a stored proposal written by <see cref="ToJson"/>.</summary>
    public static IReadOnlyList<ProposalItem> FromJson(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new JsonException("The stored proposal is empty.");
        return
        [
            .. root["items"]!.AsArray().Select(n =>
            {
                var o = n!.AsObject();
                return new ProposalItem(
                    o["ref"]!.GetValue<string>(),
                    RecordTypes.Parse(o["type"]!.GetValue<string>()),
                    o["action"]!.GetValue<string>() == "create" ? ProposalAction.Create : ProposalAction.Edit,
                    o["baseRevision"]?.GetValue<int>(),
                    o["document"]?.AsObject().DeepClone().AsObject() ?? []);
            }),
        ];
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RefPattern();
}
