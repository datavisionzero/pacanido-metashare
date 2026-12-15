using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metashare.Core.Errors;

namespace Metashare.Core.Catalog;

public enum ProposalAction
{
    Create,
    Edit,

    /// <summary>A request to archive one published record (decision record 0019). It stands alone in its proposal.</summary>
    Archive,

    /// <summary>Republishes an archived record under its original ID, optionally with changes and new file versions.</summary>
    Reactivate,

    /// <summary>A request to move a reserved OSHash of an archived video to a published video. It stands alone.</summary>
    Reassign,
}

/// <summary>Properties of the proposal actions that several services share.</summary>
public static class ProposalActions
{
    /// <summary>The actions that name an existing record by its ID rather than a temporary reference.</summary>
    public static bool NamesExistingRecord(this ProposalAction action) => action != ProposalAction.Create;

    /// <summary>The actions whose submission locks the record: edits and reactivations.</summary>
    public static bool LocksRecord(this ProposalAction action) => action is ProposalAction.Edit or ProposalAction.Reactivate;

    /// <summary>The actions that write the record's document at publication: new records, edits, and reactivations.</summary>
    public static bool WritesDocument(this ProposalAction action) => action is ProposalAction.Create or ProposalAction.Edit or ProposalAction.Reactivate;

    /// <summary>Archival and reassignment requests: single-record requests that change no document and lock nothing.</summary>
    public static bool IsStandaloneRequest(this ProposalAction action) => action is ProposalAction.Archive or ProposalAction.Reassign;

    public static bool TryParse(string? value, out ProposalAction action)
    {
        switch (value)
        {
            case "create":
                action = ProposalAction.Create;
                return true;
            case "edit":
                action = ProposalAction.Edit;
                return true;
            case "archive":
                action = ProposalAction.Archive;
                return true;
            case "reactivate":
                action = ProposalAction.Reactivate;
                return true;
            case "reassign":
                action = ProposalAction.Reassign;
                return true;
            default:
                action = default;
                return false;
        }
    }

    /// <summary>The label of a record in previews and the review queue: New, Edit, Reactivate, Archive, or Reassign.</summary>
    public static string Label(this ProposalAction action) => action switch
    {
        ProposalAction.Create => "New",
        ProposalAction.Edit => "Edit",
        ProposalAction.Reactivate => "Reactivate",
        ProposalAction.Archive => "Archive",
        _ => "Reassign",
    };
}

/// <summary>
/// One record in a proposal (decision record 0002). <paramref name="Ref"/> is the record ID for an edit, or a temporary
/// reference such as <c>new-1</c> for a new record. The document is kept as supplied until validation.
/// <paramref name="Versions"/> are new file versions of a video, published together with the proposal, and
/// <paramref name="Explanation"/> is the author's reason why a flagged new record is not a duplicate.
/// <paramref name="RemovedVersions"/> lists the IDs of published versions an edit of a video deletes, and
/// <paramref name="VersionCorrections"/> corrects the label or technical details of published versions
/// (<see cref="Catalog.VersionCorrections"/>).
/// </summary>
public sealed record ProposalItem(
    string Ref,
    RecordType Type,
    ProposalAction Action,
    int? BaseRevision,
    JsonObject Document,
    JsonArray? Versions = null,
    string? Explanation = null,
    JsonArray? RemovedVersions = null,
    JsonArray? VersionCorrections = null)
{
    /// <summary>The proposal-level members next to the document, in the shape <see cref="MergeSchema.ProposalItem"/> merges.</summary>
    public JsonObject Extras()
    {
        var extras = new JsonObject();
        if (Versions is { Count: > 0 })
        {
            extras["versions"] = Versions.DeepClone();
        }
        if (RemovedVersions is { Count: > 0 })
        {
            extras["removedVersions"] = RemovedVersions.DeepClone();
        }
        if (VersionCorrections is { Count: > 0 })
        {
            extras[Catalog.VersionCorrections.Member] = VersionCorrections.DeepClone();
        }
        if (!string.IsNullOrEmpty(Explanation))
        {
            extras["explanation"] = Explanation;
        }
        if (BaseRevision is { } revision)
        {
            extras["baseRevision"] = revision;
        }
        return extras;
    }

    /// <summary>A copy with the proposal-level members taken from merged extras.</summary>
    public ProposalItem WithExtras(JsonObject extras) => this with
    {
        Versions = extras["versions"] is JsonArray versions ? versions.DeepClone().AsArray() : null,
        RemovedVersions = extras["removedVersions"] is JsonArray { Count: > 0 } removed ? removed.DeepClone().AsArray() : null,
        VersionCorrections = extras[Catalog.VersionCorrections.Member] is JsonArray { Count: > 0 } corrected ? corrected.DeepClone().AsArray() : null,
        Explanation = extras["explanation"] is JsonValue text && text.TryGetValue<string>(out var value) ? value : null,
        BaseRevision = extras["baseRevision"] is JsonValue number && number.TryGetValue<int>(out var revision) ? revision : null,
    };

    /// <summary>The trimmed primary label as written, for lists and summaries. Empty when missing.</summary>
    public string Label => Document[Type.PrimaryField()] is JsonValue v && v.TryGetValue<string>(out var text) ? text.Trim() : "";
}

/// <summary>A proposal item as received from a client, before structural checks.</summary>
public sealed record ProposalItemInput(
    string? Ref,
    string? Type,
    string? Action,
    int? BaseRevision,
    JsonObject? Document,
    JsonArray? Versions = null,
    string? Explanation = null,
    JsonArray? RemovedVersions = null,
    JsonArray? VersionCorrections = null);

/// <summary>
/// Structural rules for proposals in drafts and submissions: item count, references, types, actions, and base
/// revisions. Field rules apply later through <see cref="RecordValidator"/>, because drafts may be incomplete.
/// </summary>
public static partial class Proposals
{
    public const int RefMaxLength = 200;

    public static string ToWire(this ProposalAction action) => action switch
    {
        ProposalAction.Create => "create",
        ProposalAction.Edit => "edit",
        ProposalAction.Archive => "archive",
        ProposalAction.Reactivate => "reactivate",
        _ => "reassign",
    };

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
            throw WorkLimits.Exceeded(WorkLimits.RecordsPerSubmission, CatalogLimits.MaxProposalItems, items.Count);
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
            if (!ProposalActions.TryParse(input.Action, out var action))
            {
                errors.Add($"{path}.action", "invalid_action", "Choose create, edit, reactivate, archive, or reassign.");
                valid = false;
            }
            else if (action is ProposalAction.Create or ProposalAction.Archive or ProposalAction.Reassign)
            {
                if (input.BaseRevision is not null)
                {
                    errors.Add($"{path}.baseRevision", "not_allowed", action == ProposalAction.Create
                        ? "A new record has no base revision."
                        : "An archival or reassignment request has no base revision.");
                    valid = false;
                }
            }
            else if (input.BaseRevision is not { } revision || revision < 1)
            {
                errors.Add($"{path}.baseRevision", "required", action == ProposalAction.Edit
                    ? "An edit needs the revision it started from."
                    : "A reactivation needs the revision of the archived record it started from.");
                valid = false;
            }
            if (action.IsStandaloneRequest() && input.Document is { Count: > 0 })
            {
                errors.Add($"{path}.document", "not_allowed", "An archival or reassignment request changes no fields. Leave the document empty.");
                valid = false;
            }
            if (action == ProposalAction.Reassign)
            {
                if (type != RecordType.Video)
                {
                    errors.Add($"{path}.type", "invalid_type", "A reassignment request names the published video that should receive the OSHash.");
                    valid = false;
                }
                else if (input.Versions is not { Count: 1 })
                {
                    errors.Add($"{path}.versions", "required", "Name exactly one reserved OSHash to reassign.");
                    valid = false;
                }
            }
            if (action == ProposalAction.Archive && input.Versions is { Count: > 0 })
            {
                errors.Add($"{path}.versions", "not_allowed", "An archival request adds no file versions.");
                valid = false;
            }
            if (input.Versions is { Count: > 0 } versions)
            {
                if (type != RecordType.Video)
                {
                    errors.Add($"{path}.versions", "not_allowed", "Only a video can have file versions.");
                    valid = false;
                }
                else if (versions.Count > CatalogLimits.MaxVersionsPerVideo)
                {
                    errors.Add($"{path}.versions", "too_many_items", $"A video can have at most {CatalogLimits.MaxVersionsPerVideo} file versions.");
                    valid = false;
                }
                else if (versions.Any(v => v is not JsonObject))
                {
                    errors.Add($"{path}.versions", "invalid_type", "Enter each file version as an object with its OSHash.");
                    valid = false;
                }
            }
            if (input.RemovedVersions is { Count: > 0 } removed)
            {
                if (type != RecordType.Video || action != ProposalAction.Edit)
                {
                    errors.Add($"{path}.removedVersions", "not_allowed", "Only an edit of a published video can delete its file versions.");
                    valid = false;
                }
                else if (removed.Count > CatalogLimits.MaxVersionsPerVideo)
                {
                    errors.Add($"{path}.removedVersions", "too_many_items", $"A video has at most {CatalogLimits.MaxVersionsPerVideo} file versions.");
                    valid = false;
                }
                else if (removed.Any(v => v is not JsonValue value || !value.TryGetValue<string>(out var id) || !IsValidRef(id)))
                {
                    errors.Add($"{path}.removedVersions", "invalid_type", "List the IDs of the file versions to delete.");
                    valid = false;
                }
                else if (removed.Select(v => v!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count() != removed.Count)
                {
                    errors.Add($"{path}.removedVersions", "duplicate_version", "List each file version only once.");
                    valid = false;
                }
            }
            if (input.VersionCorrections is { Count: > 0 } corrections)
            {
                if (type != RecordType.Video || action != ProposalAction.Edit)
                {
                    errors.Add($"{path}.versionCorrections", "not_allowed", "Only an edit of a published video can correct its file versions.");
                    valid = false;
                }
                else if (corrections.Count > CatalogLimits.MaxVersionsPerVideo)
                {
                    errors.Add($"{path}.versionCorrections", "too_many_items", $"A video has at most {CatalogLimits.MaxVersionsPerVideo} file versions.");
                    valid = false;
                }
                else if (corrections.Any(c => VersionCorrections.VersionIdOf(c) is null))
                {
                    errors.Add($"{path}.versionCorrections", "invalid_type", "Enter each correction as an object with the versionId of a published file version.");
                    valid = false;
                }
                else if (corrections.Select(VersionCorrections.VersionIdOf).Distinct(StringComparer.Ordinal).Count() != corrections.Count)
                {
                    errors.Add($"{path}.versionCorrections", "duplicate_version", "Correct each file version in one entry.");
                    valid = false;
                }
                else if (input.RemovedVersions is { Count: > 0 } deleting
                    && corrections.Select(VersionCorrections.VersionIdOf).Intersect(deleting.Select(v => (v as JsonValue)?.TryGetValue<string>(out var id) == true ? id : null), StringComparer.Ordinal).Any())
                {
                    errors.Add($"{path}.versionCorrections", "version_removed_and_corrected", "A file version that the edit deletes cannot also be corrected.");
                    valid = false;
                }
            }
            if (valid)
            {
                result.Add(new ProposalItem(reference!, type, action, input.BaseRevision, (JsonObject)(input.Document?.DeepClone() ?? new JsonObject()),
                    input.Versions is { Count: > 0 } list ? list.DeepClone().AsArray() : null,
                    string.IsNullOrWhiteSpace(input.Explanation) ? null : input.Explanation,
                    input.RemovedVersions is { Count: > 0 } removedList ? removedList.DeepClone().AsArray() : null,
                    input.VersionCorrections is { Count: > 0 } correctionList ? correctionList.DeepClone().AsArray() : null));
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
        if (item.Versions is { Count: > 0 } versions)
        {
            node["versions"] = versions.DeepClone();
        }
        if (item.Explanation is { } explanation)
        {
            node["explanation"] = explanation;
        }
        if (item.RemovedVersions is { Count: > 0 } removed)
        {
            node["removedVersions"] = removed.DeepClone();
        }
        if (item.VersionCorrections is { Count: > 0 } corrections)
        {
            node[VersionCorrections.Member] = corrections.DeepClone();
        }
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
                    ProposalActions.TryParse(o["action"]!.GetValue<string>(), out var action) ? action : throw new JsonException("Unknown proposal action."),
                    o["baseRevision"]?.GetValue<int>(),
                    o["document"]?.AsObject().DeepClone().AsObject() ?? [],
                    o["versions"]?.AsArray().DeepClone().AsArray(),
                    o["explanation"]?.GetValue<string>(),
                    o["removedVersions"]?.AsArray().DeepClone().AsArray(),
                    o[VersionCorrections.Member]?.AsArray().DeepClone().AsArray());
            }),
        ];
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RefPattern();
}
