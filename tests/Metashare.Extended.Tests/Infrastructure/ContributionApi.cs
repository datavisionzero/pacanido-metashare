using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>One Contribution API exchange: the status, the JSON body (null for empty or binary bodies), and the headers.</summary>
public sealed record ApiCall(HttpStatusCode Status, JsonNode? Body, HttpResponseHeaders Headers, byte[] Bytes, string? MediaType)
{
    public JsonObject Json => Body as JsonObject ?? throw new InvalidOperationException($"HTTP {(int)Status} has no JSON object body.");

    public string? Code => (Body as JsonObject)?["code"]?.GetValue<string>();

    public string? Header(string name) => Headers.TryGetValues(name, out var values) ? values.Single() : null;

    public string Text => Body?.ToJsonString() ?? "";

    /// <summary>Fails with the body when the status differs.</summary>
    public ApiCall Expect(HttpStatusCode status)
    {
        Assert.True(Status == status, $"Expected HTTP {(int)status}, got {(int)Status}: {Text}");
        return this;
    }

    public ApiCall Expect(HttpStatusCode status, string code)
    {
        Expect(status);
        Assert.True(Code == code, $"Expected {code}, got {Code}: {Text}");
        return this;
    }
}

/// <summary>
/// A client of the Contribution API with one key. Every response is checked against the contract: the route and
/// status must be documented, a JSON body must validate against the documented schema, an error code must be listed for
/// its status, and every authenticated answer except 401 carries the daily allowance headers.
/// </summary>
public sealed class ContributionClient(HttpClient http) : IDisposable
{
    public const string Prefix = "contributions/v1/";

    public ContributionClient(TestShare share, string key)
        : this(share.NewApiClient(key))
    {
    }

    public HttpClient Http { get; } = http;

    public static string NewOperationKey() => Guid.NewGuid().ToString("N");

    public Task<ApiCall> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null, operationKey: null);

    /// <summary>Sends a JSON body. Writes get a fresh operation ID unless one is given; pass null to send none.</summary>
    public async Task<ApiCall> SendAsync(HttpMethod method, string path, object? body, string? operationKey = "")
    {
        using var request = new HttpRequestMessage(method, Prefix + path);
        if (body is not null)
        {
            request.Content = body is string text
                ? new StringContent(text, Encoding.UTF8, "application/json")
                : JsonContent.Create(body, options: MemberClient.Json);
        }
        if (operationKey is not null)
        {
            request.Headers.Add("Idempotency-Key", operationKey.Length == 0 ? NewOperationKey() : operationKey);
        }
        return await ExchangeAsync(request);
    }

    public Task<ApiCall> PostAsync(string path, object? body, string? operationKey = "") => SendAsync(HttpMethod.Post, path, body, operationKey);

    public async Task<ApiCall> UploadAsync(byte[] bytes, string purpose = "video", string mediaType = "image/jpeg", string? operationKey = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Prefix + "images?purpose=" + purpose)
        {
            Content = new ByteArrayContent(bytes),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        if (operationKey is not null)
        {
            request.Headers.Add("Idempotency-Key", operationKey.Length == 0 ? NewOperationKey() : operationKey);
        }
        return await ExchangeAsync(request);
    }

    private async Task<ApiCall> ExchangeAsync(HttpRequestMessage request)
    {
        using var response = await Http.SendAsync(request, TestContext.Current.CancellationToken);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        JsonNode? body = null;
        if (bytes.Length > 0 && mediaType is not null && mediaType.Contains("json", StringComparison.Ordinal))
        {
            body = JsonNode.Parse(bytes);
        }
        var call = new ApiCall(response.StatusCode, body, response.Headers, bytes, mediaType);
        ContributionContract.Check(request.Method, request.RequestUri!.ToString(), call);
        return call;
    }

    public void Dispose() => Http.Dispose();
}

/// <summary>The Contribution API contract, loaded from <c>docs/api/contribution-v1.openapi.json</c>, for checking real responses.</summary>
public static partial class ContributionContract
{
    public const string BasePath = "/api/contributions/v1";

    private static readonly EvaluationOptions Strict = new() { OutputFormat = OutputFormat.List, RequireFormatValidation = true };
    private static readonly ConcurrentDictionary<string, JsonSchema> Schemas = new(StringComparer.Ordinal);
    private static int _schemaCounter;

    private static readonly Lazy<string> RepoRoot = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Metashare.slnx")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("The repository root was not found.");
    });

    public static readonly Lazy<JsonObject> Document = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot.Value, "docs", "api", "contribution-v1.openapi.json")))!.AsObject());

    /// <summary>Every operation: its path template, method, and definition.</summary>
    public static IEnumerable<(string Path, string Method, JsonObject Operation)> Operations()
    {
        foreach (var (path, item) in Document.Value["paths"]!.AsObject())
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                if (method is "get" or "post" or "put" or "patch" or "delete" or "head")
                {
                    yield return (path, method, operation!.AsObject());
                }
            }
        }
    }

    /// <summary>Checks one exchange against the contract. A HEAD request is checked as the GET of the same path.</summary>
    public static void Check(HttpMethod method, string uri, ApiCall call)
    {
        var path = new Uri(new Uri("https://share.test/api/"), uri).AbsolutePath;
        Assert.StartsWith(BasePath + "/", path, StringComparison.Ordinal);
        var relative = path[BasePath.Length..];
        var verb = method == HttpMethod.Head ? "get" : method.Method.ToLowerInvariant();
        var match = Operations().Where(o => o.Method == verb && PathPattern(o.Path).IsMatch(relative)).ToList();
        if (match.Count == 0)
        {
            // Unknown routes answer 404 or 405 with the shared error body.
            Assert.True(call.Status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Unauthorized,
                $"{method} {relative} is not in the contract but answered {(int)call.Status}.");
            return;
        }
        // Literal segments win over parameters, as in routing.
        var (template, _, operation) = match.OrderBy(o => o.Path.Count(c => c == '{')).First();
        var where = $"{method} {relative} ({operation["operationId"]})";
        var status = ((int)call.Status).ToString(CultureInfo.InvariantCulture);
        var documented = operation["responses"]![status];
        Assert.True(documented is not null, $"{where} answered HTTP {status}, which the contract does not document: {call.Text}");
        var response = Resolve(documented!);
        // The allowance answers every counted request with its headers; refusals before the count and outages carry none.
        // A refusal of the account itself (a restriction with the effect no_api_access) comes before the count
        // (decision record 0022), while a read-only restriction refuses writes after it.
        var beforeCount = (call.Body as JsonObject)?["details"]?["restriction"]?["effect"]?.GetValue<string>() == "no_api_access";
        if (call.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.ServiceUnavailable)
            && !beforeCount
            // not_found: a path ID without the documented syntax matches no operation and is answered before authentication.
            && call.Code is not ("api_access_disabled" or "daily_limit_reached" or "account_suspended" or "deletion_pending" or "share_under_review"
                or "two_factor_enrollment_required" or "email_verification_required" or "not_found"))
        {
            Assert.True(call.Header("X-RateLimit-Limit") is not null, $"{where} answered without the daily allowance headers.");
            Assert.True(call.Header("X-RateLimit-Remaining") is not null, $"{where} answered without X-RateLimit-Remaining.");
            Assert.True(call.Header("X-RateLimit-Reset") is not null, $"{where} answered without X-RateLimit-Reset.");
        }
        if (call.Body is null || method == HttpMethod.Head)
        {
            return;
        }
        var schema = response["content"]?["application/json"]?["schema"];
        Assert.True(schema is not null, $"{where} answered JSON for HTTP {status}, which the contract documents without a JSON body.");
        AssertValid(SchemaFor(schema!), call.Body, where);
        if (response["x-metashare-error-codes"] is JsonArray codes)
        {
            Assert.True(codes.Any(c => c!.GetValue<string>() == call.Code), $"{where} answered {call.Code}, which HTTP {status} does not list.");
        }
        _ = template;
    }

    /// <summary>Validates a value against a named component schema.</summary>
    public static void AssertSchema(string component, JsonNode value) =>
        AssertValid(SchemaFor(new JsonObject { ["$ref"] = "#/components/schemas/" + component }), value, component);

    public static Regex PathPattern(string template) =>
        new("^" + TemplateParameter().Replace(Regex.Escape(template), "[^/?]+") + "$", RegexOptions.CultureInvariant);

    private static JsonObject Resolve(JsonNode node)
    {
        var current = node.AsObject();
        while (current["$ref"] is JsonValue reference)
        {
            JsonNode? target = Document.Value;
            foreach (var segment in reference.GetValue<string>()[2..].Split('/'))
            {
                target = target?[segment];
            }
            current = target!.AsObject();
        }
        return current;
    }

    private static JsonSchema SchemaFor(JsonNode schema) => Schemas.GetOrAdd(schema.ToJsonString(), text =>
    {
        var components = Document.Value["components"]!["schemas"]!.ToJsonString().Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal);
        var root = JsonNode.Parse(text.Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal))!.AsObject();
        root["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        root["$id"] = $"https://contract.test/response/{Interlocked.Increment(ref _schemaCounter)}";
        root["$defs"] = JsonNode.Parse(components);
        return JsonSchema.FromText(root.ToJsonString(), new BuildOptions { SchemaRegistry = new SchemaRegistry() });
    });

    private static void AssertValid(JsonSchema schema, JsonNode instance, string where)
    {
        var result = schema.Evaluate(JsonDocument.Parse(instance.ToJsonString()).RootElement.Clone(), Strict);
        Assert.True(result.IsValid, $"The response of {where} does not match the contract: " + string.Join("; ",
            (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation} ({d.EvaluationPath}): {e.Value}")).Take(12))
            + "\n" + instance.ToJsonString());
    }

    [GeneratedRegex(@"\\\{[A-Za-z]+}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateParameter();
}

/// <summary>Request items in the Contribution API's shape.</summary>
public static class ApiItems
{
    public static JsonObject Create(string reference, string type, object document, params object[] versions)
    {
        var item = new JsonObject
        {
            ["ref"] = reference,
            ["type"] = type,
            ["action"] = "create",
            ["document"] = Node(document),
        };
        if (versions.Length > 0)
        {
            item["versions"] = Node(versions);
        }
        return item;
    }

    public static JsonObject Edit(string id, string type, int baseRevision, object changes) => new()
    {
        ["ref"] = id,
        ["type"] = type,
        ["action"] = "edit",
        ["baseRevision"] = baseRevision,
        ["changes"] = Node(changes),
    };

    public static JsonObject Patch(string reference, object changes) => new() { ["ref"] = reference, ["changes"] = Node(changes) };

    public static JsonObject Proposal(params JsonObject[] items) => new() { ["items"] = new JsonArray([.. items]) };

    public static JsonNode Node(object value) => value as JsonNode ?? JsonSerializer.SerializeToNode(value, MemberClient.Json)!;

    public static Guid SubmissionId(this ApiCall call) => Guid.Parse(call.Json["submissionId"]!.GetValue<string>());

}
