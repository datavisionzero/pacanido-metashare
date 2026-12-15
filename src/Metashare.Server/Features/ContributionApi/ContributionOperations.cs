using System.Text.Json.Nodes;
using System.Text.Json;
using Metashare.Core.Access;
using Metashare.Core.ApiKeys;
using Metashare.Core.Errors;
using Metashare.Server.Features.Access;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// The contract metadata of one Contribution API operation: its <c>operationId</c>, the key permissions it needs
/// (<c>all</c> of them, or <c>any</c> one), and whether it writes. Mirrors <c>x-metashare-permissions</c> and
/// <c>x-metashare-write</c> of the OpenAPI document; the contract test compares both.
/// </summary>
public sealed record ContributionOperation(string Id, ApiKeyScope Required, bool AnyOf, bool Write)
{
    public static ContributionOperation All(string id, ApiKeyScope scopes, bool write = false) => new(id, scopes, false, write);

    public static ContributionOperation Any(string id, ApiKeyScope scopes) => new(id, scopes, true, false);
}

/// <summary>The four key permissions in contract order.</summary>
public static class ApiPermissions
{
    public static readonly ApiKeyScope Every = ApiKeyScope.Read | ApiKeyScope.Confirm | ApiKeyScope.Contribute | ApiKeyScope.ManageSubmissions;

    public static IReadOnlyList<string> Names(ApiKeyScope scopes) =>
        [.. new[] { ApiKeyScope.Read, ApiKeyScope.Confirm, ApiKeyScope.Contribute, ApiKeyScope.ManageSubmissions }
            .Where(s => scopes.HasFlag(s)).Select(s => s.ToWire())];
}

/// <summary>
/// Runs inside the API key filter for every Contribution API endpoint. Checks the operation's key permissions against
/// the effective permissions of the request (the key's selection within the owner's current role), requires a valid
/// <c>Idempotency-Key</c> on writes, and translates errors of the shared services into the contract's shapes.
/// </summary>
public sealed class ContributionApiFilter : IEndpointFilter
{
    public const string IdempotencyHeader = "Idempotency-Key";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var operation = http.GetEndpoint()?.Metadata.GetMetadata<ContributionOperation>()
            ?? throw new InvalidOperationException("Every Contribution API endpoint declares its operation.");
        var actor = http.RequestServices.GetRequiredService<RequestActor>().Require();
        RequirePermissions(actor, operation);
        if (operation.Write)
        {
            ApiRequestContext.Of(http).OperationKey = ReadOperationKey(http);
        }
        try
        {
            return await next(context);
        }
        catch (MetashareException ex)
        {
            throw ApiErrors.Translate(ex, ApiRequestContext.Of(http));
        }
    }

    public static void RequirePermissions(Actor actor, ContributionOperation operation)
    {
        var effective = actor.EffectiveScopes & ApiPermissions.Every;
        var granted = operation.AnyOf ? (effective & operation.Required) != 0 : (effective & operation.Required) == operation.Required;
        if (granted)
        {
            return;
        }
        var missing = operation.AnyOf ? operation.Required : operation.Required & ~effective;
        var names = ApiPermissions.Names(missing);
        throw new MetashareException(ErrorKind.Forbidden, "insufficient_scope", operation.AnyOf
            ? "This API key needs one of these permissions for this operation, within your current role: " + string.Join(", ", ApiPermissions.Names(operation.Required)) + "."
            : "This API key needs these permissions for this operation, within your current role: " + string.Join(", ", names) + ".")
        {
            Details = new Dictionary<string, object?>
            {
                ["requiredPermissions"] = ApiPermissions.Names(operation.Required),
                ["missingPermissions"] = names,
                ["match"] = operation.AnyOf ? "any" : "all",
            },
        };
    }

    private static string ReadOperationKey(HttpContext http)
    {
        var values = http.Request.Headers[IdempotencyHeader];
        if (values.Count == 0 || string.IsNullOrEmpty(values[0]))
        {
            throw new MetashareException(ErrorKind.BadRequest, "idempotency_key_required",
                "Send an Idempotency-Key header with a new operation ID for this change, and reuse it for every retry of the same change.");
        }
        var key = values[0]!;
        if (values.Count > 1 || key.Length is < 16 or > 64 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new MetashareException(ErrorKind.BadRequest, "invalid_idempotency_key",
                "Use an operation ID of 16 to 64 letters, digits, hyphens, and underscores, for example a UUID.");
        }
        return key;
    }
}

/// <summary>What a handler learned about the request that error translation needs: the operation ID and the items sent.</summary>
public sealed class ApiRequestContext
{
    private static readonly object Key = new();

    public string? OperationKey { get; set; }

    /// <summary>The <c>ref</c> of each request item and the member that carries its fields (<c>document</c> or <c>changes</c>).</summary>
    public IReadOnlyList<(string Ref, string Member)> Items { get; set; } = [];

    /// <summary>The request path prefix of the items, <c>items</c> unless the request names them differently.</summary>
    public string ItemsPath { get; set; } = "items";

    /// <summary>
    /// The refs of the complete item list the shared services received, when it differs from the request's list (a
    /// patch of a draft or submission). Structural errors name items by their position in that list.
    /// </summary>
    public IReadOnlyList<string>? ServiceRefs { get; set; }

    public static ApiRequestContext Of(HttpContext http)
    {
        if (http.Items.TryGetValue(Key, out var value) && value is ApiRequestContext existing)
        {
            return existing;
        }
        var created = new ApiRequestContext();
        http.Items[Key] = created;
        return created;
    }
}

/// <summary>Translates errors of the shared services into the Contribution API contract.</summary>
public static class ApiErrors
{
    /// <summary>The proposal-level members of an item; any other field of an item error belongs to its document.</summary>
    private static readonly HashSet<string> ItemMembers = new(StringComparer.Ordinal)
    {
        "ref", "type", "action", "baseRevision", "document", "changes", "versions", "removedVersions", "versionCorrections", "explanation",
    };

    public static MetashareException Translate(MetashareException ex, ApiRequestContext request)
    {
        var code = ex.Code;
        var details = ex.Details is null ? null : new Dictionary<string, object?>(ex.Details);
        switch (code)
        {
            case "match_not_found":
                return MetashareException.NotFound("version_not_found", "This file version is not a published version of this video.");
            case "draft_exists" when details is not null && details.TryGetValue("records", out var records):
                details.Remove("records");
                details["recordIds"] = records is IEnumerable<Contributions.ProposalRecordSummary> summaries
                    ? summaries.Where(s => s.Action != "create").Select(s => s.Ref).ToList()
                    : [];
                break;
            case "records_locked" when details is not null && details.Remove("recordIds", out var locked):
                details["lockedRecordIds"] = locked;
                break;
            default:
                break;
        }
        if (details is not null && details.TryGetValue("conflicts", out var conflicts) && conflicts is IEnumerable<Core.Catalog.MergeConflict> list)
        {
            details["conflicts"] = ApiConflicts.ToApi(list);
        }
        var fields = ex.Fields.Select(f => MapField(f, request)).ToList();
        return new MetashareException(ex.Kind, code, ex.Message, fields)
        {
            Details = details,
            RetryAfterSeconds = ex.RetryAfterSeconds,
        };
    }

    /// <summary>
    /// Maps a field path of the shared services to the request body: <c>ref.field</c> of an evaluation becomes
    /// <c>items[i].document.field</c> or <c>items[i].changes.field</c> of the request item with that <c>ref</c>.
    /// </summary>
    public static FieldError MapField(FieldError field, ApiRequestContext request)
    {
        var reference = field.Ref;
        var path = field.Field;
        if (reference is not null)
        {
            var index = -1;
            for (var i = 0; i < request.Items.Count; i++)
            {
                if (request.Items[i].Ref == reference)
                {
                    index = i;
                    break;
                }
            }
            var rest = path == reference ? "" : path.StartsWith(reference + ".", StringComparison.Ordinal) ? path[(reference.Length + 1)..] : path;
            if (index >= 0)
            {
                var item = $"{request.ItemsPath}[{index}]";
                var head = rest.Split('.', '[')[0];
                if (head == "document" && request.Items[index].Member == "changes")
                {
                    rest = "changes" + rest["document".Length..];
                    head = "changes";
                }
                path = rest.Length == 0 ? $"{item}.ref"
                    : ItemMembers.Contains(head) ? $"{item}.{rest}"
                    : $"{item}.{request.Items[index].Member}.{rest}";
            }
            return field with { Field = path };
        }
        // Structural errors name items by position in the list the services received, which is the request's list.
        if (path.StartsWith("items[", StringComparison.Ordinal))
        {
            var close = path.IndexOf(']', StringComparison.Ordinal);
            if (close > 6 && int.TryParse(path.AsSpan(6, close - 6), out var position) && request.ServiceRefs is { } serviceRefs)
            {
                if (position >= serviceRefs.Count)
                {
                    return field;
                }
                var reference2 = serviceRefs[position];
                var suffix2 = path[(close + 1)..].TrimStart('.');
                return MapField(new FieldError(suffix2.Length == 0 ? reference2 : $"{reference2}.{suffix2}", field.Code, field.Message, reference2), request);
            }
            if (close > 6 && int.TryParse(path.AsSpan(6, close - 6), out var index) && index < request.Items.Count)
            {
                var item = request.Items[index];
                var suffix = path[(close + 1)..];
                if (suffix.StartsWith(".document", StringComparison.Ordinal) && item.Member == "changes")
                {
                    suffix = ".changes" + suffix[".document".Length..];
                }
                return field with { Field = $"{request.ItemsPath}[{index}]{suffix}", Ref = item.Ref };
            }
        }
        return field;
    }
}

/// <summary>Merge conflicts in the contract's shape: the client's side is <c>proposed</c>, not the web app's <c>draft</c>.</summary>
public static class ApiConflicts
{
    public static IReadOnlyList<JsonObject> ToApi(IEnumerable<Core.Catalog.MergeConflict> conflicts) =>
        [.. conflicts.Select(ToApi)];

    public static JsonObject ToApi(Core.Catalog.MergeConflict conflict)
    {
        var node = JsonSerializer.SerializeToNode(conflict, ApiJson.Options)!.AsObject();
        if (node.Remove("draft", out var proposed))
        {
            node["proposed"] = proposed;
        }
        return node;
    }
}
