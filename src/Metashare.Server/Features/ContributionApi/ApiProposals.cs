using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Catalog;
using Metashare.Core.Errors;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// Translates between the Contribution API's proposal items and the items of the shared services (decision record
/// 0022). A new record carries its complete <c>document</c>. An edit or reactivation carries <c>changes</c>: an absent
/// field stays, <c>null</c>, an empty list, or blank text clears it, and a value replaces it. The changes are applied
/// to the record's document at <c>baseRevision</c>, so the shared evaluator's three-way merge carries over every
/// field the client did not name from the latest published record. Revisions and draft updates patch the items one
/// level up, matched by <c>ref</c>. Nothing here decides validity: the shared services validate the result.
/// </summary>
public sealed class ApiProposals(MetashareDbContext db, ContentReports.ContentRestrictions restrictions)
{
    private static readonly HashSet<string> ItemMembers = new(StringComparer.Ordinal)
    {
        "ref", "type", "action", "baseRevision", "document", "changes", "versions", "removedVersions", "versionCorrections", "explanation",
    };

    /// <summary>Converts complete request items into service inputs and records the item refs for error paths.</summary>
    public async Task<IReadOnlyList<ProposalItemInput?>> ToInputsAsync(
        IReadOnlyList<JsonObject?>? items, ApiRequestContext request, CancellationToken cancellationToken)
    {
        if (items is null)
        {
            return [];
        }
        var parsed = items.Select((item, index) => Read(item, $"items[{index}]")).ToList();
        request.Items = [.. parsed.Select(p => (p?.Ref ?? "", p?.Member ?? "document"))];
        var bases = await BaseDocumentsAsync(parsed.Where(p => p is { Member: "changes" }).Select(p => (p!.Ref, p.BaseRevision)), cancellationToken);
        return [.. parsed.Select(p => p is null ? null : p.ToInput(bases))];
    }

    /// <summary>
    /// Applies patch items and removals to the items a draft or submission holds now. An item with a known <c>ref</c>
    /// is changed in place; a new <c>ref</c> adds a complete item; items not mentioned stay.
    /// </summary>
    public async Task<IReadOnlyList<ProposalItem>> PatchAsync(
        IReadOnlyList<ProposalItem> current, IReadOnlyList<JsonObject?>? patches, IReadOnlyList<string>? removeItems, ApiRequestContext request,
        CancellationToken cancellationToken)
    {
        var errors = new FieldErrors();
        var result = current.ToList();
        var parsed = (patches ?? []).Select((item, index) => ReadPatch(item, $"items[{index}]")).ToList();
        request.Items = [.. parsed.Select(p => (p.Ref, p.Body.ContainsKey("changes") ? "changes" : "document"))];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < parsed.Count; i++)
        {
            if (!seen.Add(parsed[i].Ref))
            {
                errors.Add($"items[{i}].ref", "duplicate_ref", "Each record can appear only once in a revision.");
            }
        }
        for (var j = 0; j < (removeItems?.Count ?? 0); j++)
        {
            var reference = removeItems![j];
            if (seen.Contains(reference))
            {
                errors.Add($"removeItems[{j}]", "duplicate_ref", "Remove an item or change it, not both.");
            }
            else if (result.RemoveAll(i => i.Ref == reference) == 0)
            {
                errors.Add($"removeItems[{j}]", "unknown_reference", "This item is not part of the proposal.");
            }
        }
        errors.ThrowIfAny();

        var newItems = parsed.Select((p, index) => (p, index)).Where(x => result.All(i => i.Ref != x.p.Ref)).ToList();
        var bases = await BaseDocumentsAsync(newItems.Where(x => x.p.Body["action"] is JsonValue a && a.GetValueKind() == JsonValueKind.String && a.GetValue<string>() is "edit" or "reactivate")
            .Select(x => (x.p.Ref, x.p.Body["baseRevision"] is JsonValue v && v.TryGetValue<int>(out var r) ? (int?)r : null)), cancellationToken);
        foreach (var (patch, index) in parsed.Select((p, index) => (p, index)))
        {
            var position = result.FindIndex(i => i.Ref == patch.Ref);
            if (position < 0)
            {
                // A new item must be complete, like an item of a new proposal.
                var item = Read(patch.Body, $"items[{index}]")!;
                var input = item.ToInput(bases);
                try
                {
                    result.Add(Proposals.Parse([input])[0]);
                }
                catch (MetashareException ex) when (ex.Kind == ErrorKind.Validation)
                {
                    // The item was parsed alone; name it by its position in the request.
                    throw new MetashareException(ex.Kind, ex.Code, ex.Message,
                        [.. ex.Fields.Select(f => f.Field.StartsWith("items[0]", StringComparison.Ordinal) ? f with { Field = $"items[{index}]" + f.Field["items[0]".Length..] } : f)])
                    {
                        Details = ex.Details,
                    };
                }
                continue;
            }
            result[position] = Apply(result[position], patch.Body, $"items[{index}]", errors);
        }
        errors.ThrowIfAny();
        return result;
    }

    /// <summary>The items of the shared services as the API shows them: <c>changes</c> against the base revision for existing records.</summary>
    public async Task<IReadOnlyList<JsonObject>> ToApiAsync(IReadOnlyList<ProposalItem> items, CancellationToken cancellationToken)
    {
        var edits = items.Where(i => i.Action is ProposalAction.Edit or ProposalAction.Reactivate).ToList();
        var bases = await BaseDocumentsAsync(edits.Select(i => (i.Ref, i.BaseRevision)), cancellationToken);
        return [.. items.Select(item =>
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
            switch (item.Action)
            {
                case ProposalAction.Create:
                    node["document"] = item.Document.DeepClone();
                    break;
                case ProposalAction.Edit or ProposalAction.Reactivate:
                    var baseline = bases.TryGetValue(item.Ref, out var found) ? found : [];
                    node["changes"] = Diff(baseline, item.Document);
                    break;
                default:
                    break;
            }
            if (item.Versions is { Count: > 0 } versions)
            {
                node["versions"] = versions.DeepClone();
            }
            if (item.RemovedVersions is { Count: > 0 } removed)
            {
                node["removedVersions"] = removed.DeepClone();
            }
            if (item.VersionCorrections is { Count: > 0 } corrections)
            {
                node["versionCorrections"] = corrections.DeepClone();
            }
            if (item.Explanation is { } explanation)
            {
                node["explanation"] = explanation;
            }
            return node;
        })];
    }

    /// <summary>The current revision of each existing record the items name.</summary>
    public async Task<IReadOnlyDictionary<string, int>> CurrentRevisionsAsync(IEnumerable<ProposalItem> items, CancellationToken cancellationToken)
    {
        var ids = items.Where(i => i.Action.NamesExistingRecord()).Select(i => i.Ref).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<string, int>();
        }
        var withheld = (await restrictions.CurrentAsync(cancellationToken)).WithheldIds;
        return await db.Set<RecordEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.Id) && !withheld.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Revision, StringComparer.Ordinal, cancellationToken);
    }

    public static ProposalItemInput ToInput(ProposalItem item) => new(
        item.Ref, item.Type.ToWire(), item.Action.ToWire(), item.BaseRevision, item.Document.DeepClone().AsObject(),
        item.Versions?.DeepClone().AsArray(), item.Explanation, item.RemovedVersions?.DeepClone().AsArray(), item.VersionCorrections?.DeepClone().AsArray());

    /// <summary>The fields of <paramref name="proposed"/> that differ from <paramref name="baseline"/>; removed fields are null.</summary>
    public static JsonObject Diff(JsonObject baseline, JsonObject proposed)
    {
        var changes = new JsonObject();
        foreach (var (key, value) in proposed)
        {
            if (!baseline.TryGetPropertyValue(key, out var before) || !JsonNode.DeepEquals(before, value))
            {
                changes[key] = value?.DeepClone();
            }
        }
        foreach (var (key, _) in baseline)
        {
            if (!proposed.ContainsKey(key))
            {
                changes[key] = null;
            }
        }
        return changes;
    }

    /// <summary>Applies <c>changes</c> to a document: null, blank text, and empty lists remove the field; values replace it.</summary>
    public static JsonObject ApplyChanges(JsonObject document, JsonObject changes)
    {
        var result = document.DeepClone().AsObject();
        foreach (var (key, value) in changes)
        {
            if (Clears(value))
            {
                result.Remove(key);
            }
            else
            {
                result[key] = value!.DeepClone();
            }
        }
        return result;
    }

    private static bool Clears(JsonNode? value) => value switch
    {
        null => true,
        JsonArray { Count: 0 } => true,
        JsonValue text when text.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(text.GetValue<string>()) => true,
        _ => false,
    };

    /// <summary>
    /// The document of each record at its base revision, or its current document when the detailed history no longer
    /// holds that revision; the shared merge then asks for an explicit choice where the values differ. Content a
    /// moderator hid is left out, as in every member read; the shared evaluation keeps it where it is.
    /// </summary>
    private async Task<Dictionary<string, JsonObject>> BaseDocumentsAsync(IEnumerable<(string Ref, int? BaseRevision)> wanted, CancellationToken cancellationToken)
    {
        var list = wanted.Where(w => w.Ref.Length > 0).DistinctBy(w => w.Ref).ToList();
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (list.Count == 0)
        {
            return result;
        }
        var ids = list.Select(w => w.Ref).ToArray();
        var revisions = await db.Set<RecordRevisionEntity>().AsNoTracking()
            .Where(r => ids.Contains(r.RecordId) && r.Document != null)
            .Select(r => new { r.RecordId, r.Revision, r.Document })
            .ToListAsync(cancellationToken);
        var records = await db.Set<RecordEntity>().AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.Type, r.Document }).ToListAsync(cancellationToken);
        var snapshot = await restrictions.CurrentAsync(cancellationToken);
        foreach (var (reference, revision) in list)
        {
            var record = records.FirstOrDefault(r => r.Id == reference);
            var stored = revisions.FirstOrDefault(r => r.RecordId == reference && r.Revision == revision)?.Document ?? record?.Document;
            if (record is not null && stored is not null && JsonNode.Parse(stored) is JsonObject document)
            {
                result[reference] = snapshot.Filter(reference, RecordTypes.Parse(record.Type), document);
            }
        }
        return result;
    }

    private static ProposalItem Apply(ProposalItem item, JsonObject patch, string path, FieldErrors errors)
    {
        if (patch["type"] is JsonValue type && type.GetValue<string>() != item.Type.ToWire())
        {
            errors.Add($"{path}.type", "not_allowed", "The type of an item cannot change. Remove the item and add a new one.");
        }
        if (patch["action"] is JsonValue action && action.GetValue<string>() != item.Action.ToWire())
        {
            errors.Add($"{path}.action", "not_allowed", "The action of an item cannot change. Remove the item and add a new one.");
        }
        var document = item.Document;
        if (patch["document"] is JsonObject documentPatch)
        {
            if (item.Action != ProposalAction.Create)
            {
                errors.Add($"{path}.document", "not_allowed", "Send changes for an existing record, not a document.");
            }
            document = MergeMembers(document, documentPatch);
        }
        if (patch["changes"] is JsonObject changes)
        {
            // In a patch, changes work on every item with a document: on top of a new record's document as well as an
            // existing record's proposed fields.
            if (item.Action is not (ProposalAction.Create or ProposalAction.Edit or ProposalAction.Reactivate))
            {
                errors.Add($"{path}.changes", "not_allowed", "An archival or reassignment request carries no record fields.");
            }
            document = item.Action == ProposalAction.Create ? MergeMembers(document, changes) : ApplyChanges(document, changes);
        }
        var result = item with { Document = document };
        if (patch.TryGetPropertyValue("baseRevision", out var baseRevision))
        {
            result = result with { BaseRevision = baseRevision is JsonValue r && r.TryGetValue<int>(out var number) ? number : null };
        }
        if (patch.TryGetPropertyValue("versions", out var versions))
        {
            result = result with { Versions = versions?.DeepClone().AsArray() };
        }
        if (patch.TryGetPropertyValue("removedVersions", out var removedVersions))
        {
            result = result with { RemovedVersions = removedVersions?.DeepClone().AsArray() };
        }
        if (patch.TryGetPropertyValue("versionCorrections", out var corrections))
        {
            result = result with { VersionCorrections = corrections?.DeepClone().AsArray() };
        }
        if (patch.TryGetPropertyValue("explanation", out var explanation))
        {
            result = result with { Explanation = explanation is JsonValue e && e.TryGetValue<string>(out var text) ? text : null };
        }
        return result;
    }

    /// <summary>A member-wise patch of a new record's document: absent members stay, null removes, values replace.</summary>
    private static JsonObject MergeMembers(JsonObject document, JsonObject patch)
    {
        var result = document.DeepClone().AsObject();
        foreach (var (key, value) in patch)
        {
            if (value is null)
            {
                result.Remove(key);
            }
            else
            {
                result[key] = value.DeepClone();
            }
        }
        return result;
    }

    private static (string Ref, JsonObject Body) ReadPatch(JsonObject? item, string path)
    {
        if (item is null)
        {
            throw ApiJson.Invalid($"{path} must be an object.");
        }
        CheckMembers(item, path);
        if (item["ref"] is not JsonValue reference || reference.GetValueKind() != JsonValueKind.String)
        {
            throw MetashareException.Validation([new FieldError($"{path}.ref", "required", "Name the item with its ref.")]);
        }
        foreach (var member in new[] { "document", "changes" })
        {
            if (item.TryGetPropertyValue(member, out var value) && value is not (null or JsonObject))
            {
                throw ApiJson.Invalid($"{path}.{member} must be an object.");
            }
        }
        return (reference.GetValue<string>(), item);
    }

    private static ParsedItem? Read(JsonObject? item, string path)
    {
        if (item is null)
        {
            return null;
        }
        CheckMembers(item, path);
        string? Text(string member) => item[member] switch
        {
            null => null,
            JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
            _ => throw ApiJson.Invalid($"{path}.{member} must be a string."),
        };
        JsonObject? Object(string member) => item[member] switch
        {
            null => null,
            JsonObject o => o,
            _ => throw ApiJson.Invalid($"{path}.{member} must be an object."),
        };
        JsonArray? Array(string member) => item[member] switch
        {
            null => null,
            JsonArray a => a,
            _ => throw ApiJson.Invalid($"{path}.{member} must be an array."),
        };
        int? baseRevision = item["baseRevision"] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<int>(out var number) => number,
            _ => throw ApiJson.Invalid($"{path}.baseRevision must be an integer."),
        };
        var action = Text("action");
        var document = Object("document");
        var changes = Object("changes");
        var errors = new FieldErrors();
        var existing = action is "edit" or "reactivate";
        if (existing && document is not null)
        {
            errors.Add($"{path}.document", "not_allowed", "Send the changed fields of an existing record in changes, not a document.");
        }
        if (!existing && changes is not null)
        {
            errors.Add($"{path}.changes", "not_allowed", action == "create"
                ? "Send the complete new record in document."
                : "An archival or reassignment request changes no fields.");
        }
        errors.ThrowIfAny();
        return new ParsedItem(
            Text("ref") ?? "", Text("type"), action, baseRevision, document, changes,
            Array("versions"), Text("explanation"), Array("removedVersions"), Array("versionCorrections"),
            existing ? "changes" : "document");
    }

    private static void CheckMembers(JsonObject item, string path)
    {
        foreach (var (key, _) in item)
        {
            if (!ItemMembers.Contains(key))
            {
                throw ApiJson.Invalid($"{path}.{key} is not a member of a proposal item.");
            }
        }
    }

    private sealed record ParsedItem(
        string Ref, string? Type, string? Action, int? BaseRevision, JsonObject? Document, JsonObject? Changes,
        JsonArray? Versions, string? Explanation, JsonArray? RemovedVersions, JsonArray? VersionCorrections, string Member)
    {
        public ProposalItemInput ToInput(IReadOnlyDictionary<string, JsonObject> bases)
        {
            var document = Member == "changes"
                ? ApplyChanges(bases.TryGetValue(Ref, out var baseline) ? baseline : [], Changes ?? [])
                : Document?.DeepClone().AsObject() ?? [];
            return new ProposalItemInput(Ref, Type, Action, BaseRevision, document,
                Versions?.DeepClone().AsArray(), Explanation, RemovedVersions?.DeepClone().AsArray(), VersionCorrections?.DeepClone().AsArray());
        }
    }
}
