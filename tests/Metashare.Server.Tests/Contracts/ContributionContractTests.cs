using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace Metashare.Server.Tests.Contracts;

/// <summary>
/// M4-01: the Contribution API contract (<c>docs/api/contribution-v1.openapi.json</c>) is valid OpenAPI 3.1 at version
/// 1.0.0-draft.4, every operation documents its key permissions, examples, and failure responses, and every inline
/// example and every worked example in <c>docs/api/examples/contribution/</c> validates against its schema. The
/// OpenAPI 3.1 document schema is the official one (https://spec.openapis.org/oas/3.1/schema/2022-10-07), vendored
/// next to this file so the check needs no network.
/// </summary>
public sealed partial class ContributionContractTests
{
    private const string ContractVersion = "1.0.0-draft.4";
    private const string BasePath = "/api/contributions/v1";
    private static readonly string[] Permissions = ["read", "confirm", "contribute", "manage_submissions"];
    private static readonly string[] Roles = ["reader", "contributor", "trusted_contributor", "moderator", "administrator"];
    private static readonly string[] Methods = ["get", "put", "post", "delete", "patch", "head", "options", "trace"];
    private static readonly EvaluationOptions Strict = new() { OutputFormat = OutputFormat.List, RequireFormatValidation = true };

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

    private static readonly Lazy<JsonObject> Contract = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot.Value, "docs", "api", "contribution-v1.openapi.json")))!.AsObject());

    private static JsonObject Components => Contract.Value["components"]!.AsObject();

    [Fact]
    public void Contract_is_the_current_draft_under_the_contribution_base_path()
    {
        var contract = Contract.Value;
        Assert.StartsWith("3.1.", contract["openapi"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(ContractVersion, contract["info"]!["version"]!.GetValue<string>());
        Assert.Equal(BasePath, contract["servers"]!.AsArray().Single()!["url"]!.GetValue<string>());
        var discovery = Components["schemas"]!["Capabilities"]!["properties"]!;
        Assert.Equal(ContractVersion, discovery["contractVersion"]!["const"]!.GetValue<string>());
        foreach (var guide in new[] { "contribution-v1.md", "integration-guide.md" })
        {
            var introduction = File.ReadLines(Path.Combine(RepoRoot.Value, "docs", "api", guide))
                .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal));
            Assert.Contains(introduction, line => line.Contains(ContractVersion, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("/proposals")]
    [InlineData("/match-observations")]
    [Trait("Case", "MF4-01")]
    public void The_guide_demonstrates_valid_proposal_and_observation_requests(string path)
    {
        var guide = File.ReadAllText(Path.Combine(RepoRoot.Value, "docs", "api", "contribution-v1.md")).ReplaceLineEndings("\n");
        var requests = guide.Split("```http\n", StringSplitOptions.None).Skip(1)
            .Where(block => block.StartsWith($"POST {BasePath}{path} HTTP/1.1\n", StringComparison.Ordinal))
            .Select(block => block.Split("\n```", 2)[0])
            .ToArray();
        Assert.NotEmpty(requests);
        var operation = Contract.Value["paths"]![path]!["post"]!;
        var schema = BuildSchema(Resolve(operation["requestBody"]!)["content"]!["application/json"]!["schema"]!);
        foreach (var request in requests)
        {
            var parts = request.Split("\n\n", 2);
            var headers = parts[0].Split('\n').Skip(1).Select(line => line.Split(':', 2))
                .ToDictionary(pair => pair[0], pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase);
            Assert.Equal("share.example", headers["Host"]);
            Assert.True(headers.TryGetValue("Authorization", out var authorization)
                && authorization.StartsWith("Bearer mshr_EXAMPLE_", StringComparison.Ordinal),
                $"The guide request for {path} must use a placeholder bearer key.");
            Assert.Matches(OperationIdPattern(), headers["Idempotency-Key"]);
            Assert.Equal("application/json", headers["Content-Type"]);
            AssertValid(schema, JsonNode.Parse(parts[1])!, $"guide request for {path}");
        }
    }

    [Fact]
    public void Draft_four_retires_library_comparison_and_keeps_both_known_record_reads()
    {
        var paths = Contract.Value["paths"]!.AsObject();
        Assert.False(paths.ContainsKey("/records/resolve"));
        foreach (var name in new[] { "ResolveInput", "ResolveResult", "Candidate" })
        {
            Assert.False(Components["schemas"]!.AsObject().ContainsKey(name));
        }
        foreach (var path in new[] { "/records/batch", "/records/changes" })
        {
            var operation = paths[path]!["post"]!;
            Assert.False(operation["x-metashare-write"]!.GetValue<bool>());
            Assert.Equal(Permissions, operation["x-metashare-permissions"]!["any"]!.AsArray().Select(p => p!.GetValue<string>()));
        }
    }

    [Fact]
    public void Validation_is_the_only_evaluation_without_submission_and_documents_no_claim()
    {
        // Decision record 0048: the previews that flagged a conflicting OSHash as a claim left the contract.
        Assert.DoesNotContain(Operations(), o => o.Path.EndsWith("/preview", StringComparison.Ordinal));
        Assert.DoesNotContain(Operations(), o => o.Operation["x-metashare-flags-claims"] is not null);
        Assert.False(Components["schemas"]!.AsObject().ContainsKey("HashClaim"));
        Assert.False(Components["schemas"]!["Issue"]!["properties"]!.AsObject().ContainsKey("claim"));
        var paths = Contract.Value["paths"]!;
        foreach (var (prefix, write) in new[] { ("/proposals", ""), ("/drafts/{draftId}", "/submit"), ("/submissions/{submissionId}", "/revisions") })
        {
            var check = paths[prefix + "/validate"]!["post"]!;
            Assert.False(check["x-metashare-write"]!.GetValue<bool>());
            Assert.DoesNotContain((check["parameters"]?.AsArray() ?? []).Select(p => Resolve(p!)), p => p["name"]?.GetValue<string>() == "Idempotency-Key");
            Assert.True(JsonNode.DeepEquals(paths[prefix + write]!["post"]!["x-metashare-permissions"], check["x-metashare-permissions"]));
            Assert.Equal("#/components/schemas/Preview", check["responses"]!["200"]!["content"]!["application/json"]!["schema"]!["$ref"]!.GetValue<string>());
            // A request that cannot be evaluated answers like the write it prepares.
            Assert.Equal("validation_failed", Assert.Single(check["responses"]!["422"]!["x-metashare-error-codes"]!.AsArray())!.GetValue<string>());
        }
    }

    [Fact]
    public void Observation_contract_limits_file_data_and_returns_only_ordered_statuses()
    {
        var operation = Contract.Value["paths"]!["/match-observations"]!["post"]!;
        Assert.True(operation["x-metashare-write"]!.GetValue<bool>());
        Assert.Equal("confirm", Assert.Single(operation["x-metashare-permissions"]!["all"]!.AsArray())!.GetValue<string>());
        var request = operation["requestBody"]!["content"]!["application/json"]!;
        var input = BuildSchema(request["schema"]!);
        foreach (var field in new[] { "path", "filename", "libraryId", "fileSize", "durationSeconds", "width", "height" })
        {
            var invalid = request["example"]!.DeepClone();
            invalid["items"]![0]![field] = "unexpected";
            Assert.False(input.Evaluate(ToElement(invalid), Strict).IsValid);
        }
        var result = operation["responses"]!["200"]!["content"]!["application/json"]!;
        var output = BuildSchema(result["schema"]!);
        foreach (var status in new[] { "counted", "already_counted", "own_match", "disputed", "unavailable" })
        {
            var body = result["example"]!.DeepClone();
            body["items"]![0]!["status"] = status;
            Assert.True(output.Evaluate(ToElement(body), Strict).IsValid);
        }
        // The contract documents nothing but a status per input: no hash, ID, or evidence comes back.
        Assert.Equal(["status"], Components["schemas"]!["MatchObservationResults"]!["properties"]!["items"]!["items"]!["properties"]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void Read_extensions_are_always_reported_and_proofs_belong_only_to_directly_published_batch_items()
    {
        var discovery = BuildSchema(Components["schemas"]!["Capabilities"]!);
        var example = Components["examples"]!["Contributor"]!["value"]!;
        AssertValid(discovery, example, "discovery");
        foreach (var flag in new[] { "recordReadProof", "studioLogoArtwork" })
        {
            // Every share of this contract reports both flags, so a client never has to guess from their absence.
            var copy = example.DeepClone().AsObject();
            Assert.True(copy.Remove(flag));
            Assert.False(discovery.Evaluate(ToElement(copy), Strict).IsValid);
            copy[flag] = "true";
            Assert.False(discovery.Evaluate(ToElement(copy), Strict).IsValid);
        }

        var batch = BuildSchema(Components["schemas"]!["BatchRecord"]!);
        var item = Contract.Value["paths"]!["/records/batch"]!["post"]!["responses"]!["200"]!["content"]!["application/json"]!["example"]!["items"]![0]!.DeepClone();
        AssertValid(batch, item, "batch without proof");
        item["readProof"] = "ExampleReadProof";
        AssertValid(batch, item, "published batch");
        // A later contract version may add members to a published row. An unavailable row stays id and status alone.
        item["laterAddition"] = true;
        AssertValid(batch, item, "published batch with a later addition");
        item.AsObject().Remove("laterAddition");
        item["status"] = "merged";
        Assert.False(batch.Evaluate(ToElement(item), Strict).IsValid);
        var missing = new JsonObject { ["id"] = item["id"]!.DeepClone(), ["status"] = "missing" };
        AssertValid(batch, missing, "missing batch row");
        missing["laterAddition"] = true;
        Assert.False(batch.Evaluate(ToElement(missing), Strict).IsValid);
    }

    [Fact]
    public void Profile_export_is_always_reported_in_discovery_and_has_only_the_pacanido_file_members()
    {
        var discovery = BuildSchema(Components["schemas"]!["Capabilities"]!);
        var legacy = Components["examples"]!["Contributor"]!["value"]!.DeepClone();
        Assert.True(legacy["profile"]!.AsObject().Remove("exportAvailable"));
        Assert.False(discovery.Evaluate(ToElement(legacy), Strict).IsValid);
        legacy["profile"]!["exportAvailable"] = "true";
        Assert.False(discovery.Evaluate(ToElement(legacy), Strict).IsValid);

        var operation = Contract.Value["paths"]!["/profile/export"]!["get"]!;
        Assert.False(operation["x-metashare-write"]!.GetValue<bool>());
        Assert.Equal("read", Assert.Single(operation["x-metashare-permissions"]!["all"]!.AsArray())!.GetValue<string>());
        var media = operation["responses"]!["200"]!["content"]!["application/json"]!;
        var schema = BuildSchema(media["schema"]!);
        var standard = media["examples"]!["standard"]!["value"]!.DeepClone();
        standard["publisherRevision"] = 1;
        Assert.False(schema.Evaluate(ToElement(standard), Strict).IsValid);
        var custom = media["examples"]!["custom"]!["value"]!.DeepClone();
        custom["requirements"] = new JsonObject();
        Assert.False(schema.Evaluate(ToElement(custom), Strict).IsValid);
        custom.AsObject().Remove("requirements");
        custom.AsObject().Remove("publisherRevision");
        Assert.False(schema.Evaluate(ToElement(custom), Strict).IsValid);
    }

    [Fact]
    public void Contract_is_valid_OpenAPI_3_1()
    {
        var schemaText = File.ReadAllText(Path.Combine(RepoRoot.Value, "tests", "Metashare.Server.Tests", "Contracts", "openapi-3.1-schema-2022-10-07.json"));
        var schema = JsonSchema.FromText(schemaText, NewBuildOptions());
        AssertValid(schema, Contract.Value, "the OpenAPI 3.1 document schema");
        var artwork = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot.Value, "docs", "api", "artwork.openapi.json")))!;
        AssertValid(schema, artwork, "the Metadata Source artwork supplement");
    }

    [Fact]
    public void Every_component_schema_is_a_valid_JSON_Schema_2020_12()
    {
        foreach (var (name, schema) in Components["schemas"]!.AsObject())
        {
            var result = MetaSchemas.Draft202012.Evaluate(ToElement(schema!), Strict);
            Assert.True(result.IsValid, $"Schema {name} is not valid JSON Schema 2020-12: {Describe(result)}");
        }
    }

    [Fact]
    public void Every_operation_documents_permissions_examples_and_failures()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, method, operation) in Operations())
        {
            var id = operation["operationId"]?.GetValue<string>();
            Assert.False(string.IsNullOrEmpty(id), $"{method} {path} has no operationId.");
            Assert.True(ids.Add(id!), $"The operationId {id} is used twice.");

            var permissions = operation["x-metashare-permissions"]?.AsObject();
            Assert.True(permissions is { Count: 1 }, $"{id} lacks x-metashare-permissions with exactly one of all or any.");
            var (kind, list) = permissions!.Single();
            Assert.Contains(kind, new[] { "all", "any" });
            var names = list!.AsArray().Select(p => p!.GetValue<string>()).ToList();
            Assert.NotEmpty(names);
            Assert.All(names, p => Assert.Contains(p, Permissions));
            Assert.Contains(operation["x-metashare-minimum-role"]?.GetValue<string>(), Roles);
            var write = operation["x-metashare-write"]?.GetValue<bool>();
            Assert.True(write is not null, $"{id} lacks x-metashare-write.");

            var description = operation["description"]?.GetValue<string>() ?? "";
            Assert.Contains("**Key permissions:**", description, StringComparison.Ordinal);
            Assert.Contains("**Vision:** [", description, StringComparison.Ordinal);

            var parameters = (operation["parameters"]?.AsArray() ?? []).Select(p => Resolve(p!)).ToList();
            if (write == true)
            {
                Assert.True(parameters.Any(p => p["name"]?.GetValue<string>() == "Idempotency-Key" && p["required"]?.GetValue<bool>() == true),
                    $"Write {id} does not require the Idempotency-Key header.");
            }
            foreach (var parameter in parameters)
            {
                Assert.True(parameter["example"] is not null || parameter["examples"] is not null,
                    $"Parameter {parameter["name"]} of {id} has no example.");
            }
            if (operation["requestBody"] is { } requestBody)
            {
                foreach (var (mediaType, content) in Resolve(requestBody)["content"]!.AsObject())
                {
                    Assert.True(content!["example"] is not null || content["examples"] is JsonObject { Count: > 0 },
                        $"The {mediaType} request body of {id} has no example.");
                }
            }

            var responses = operation["responses"]!.AsObject();
            foreach (var status in new[] { "401", "403", "429", "503" })
            {
                Assert.True(responses.ContainsKey(status), $"{id} does not document HTTP {status}.");
            }
            if (write == true || operation["requestBody"] is not null)
            {
                Assert.True(responses.ContainsKey("400"), $"{id} does not document HTTP 400.");
            }
            Assert.Contains(responses, r => r.Key.StartsWith('2'));
            foreach (var (status, node) in responses)
            {
                var response = Resolve(node!);
                if (status.StartsWith('2'))
                {
                    foreach (var (mediaType, content) in response["content"]?.AsObject() ?? [])
                    {
                        Assert.True(content!["example"] is not null || content["examples"] is JsonObject { Count: > 0 },
                            $"The {status} {mediaType} response of {id} has no example.");
                    }
                }
                else if (status[0] is '4' or '5' && status != "304")
                {
                    var codes = response["x-metashare-error-codes"]?.AsArray();
                    Assert.True(codes is { Count: > 0 }, $"The {status} response of {id} lists no error codes.");
                    var json = response["content"]?["application/json"];
                    Assert.True(json is not null, $"The {status} response of {id} has no JSON error body.");
                    Assert.Equal("#/components/schemas/Error", json!["schema"]!["$ref"]!.GetValue<string>());
                    var examples = json["examples"]?.AsObject();
                    Assert.True(examples is { Count: > 0 }, $"The {status} response of {id} has no example.");
                    var listed = codes!.Select(c => c!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                    foreach (var (_, example) in examples!)
                    {
                        var code = ExampleValue(example!)["code"]!.GetValue<string>();
                        Assert.True(listed.Contains(code), $"The {status} example of {id} uses {code}, which the response does not list.");
                    }
                }
            }
        }
        Assert.True(ids.Count >= 25, "The contract lost operations.");
    }

    [Fact]
    public void Every_inline_example_validates_against_its_schema()
    {
        var checkedExamples = 0;
        foreach (var (path, method, operation) in Operations())
        {
            var id = operation["operationId"]!.GetValue<string>();
            foreach (var parameter in (operation["parameters"]?.AsArray() ?? []).Select(p => Resolve(p!)))
            {
                if (parameter["example"] is { } example)
                {
                    AssertValid(BuildSchema(parameter["schema"]!), example, $"parameter {parameter["name"]} of {id}");
                    checkedExamples++;
                }
            }
            if (operation["requestBody"] is { } requestBody)
            {
                checkedExamples += CheckContent(Resolve(requestBody)["content"]!.AsObject(), $"request of {id}");
            }
            foreach (var (status, node) in operation["responses"]!.AsObject())
            {
                if (Resolve(node!)["content"] is JsonObject content)
                {
                    checkedExamples += CheckContent(content, $"{status} response of {id} ({method.ToUpperInvariant()} {path})");
                }
            }
        }
        Assert.True(checkedExamples > 100, $"Only {checkedExamples} examples were checked.");
    }

    [Fact]
    public void Worked_examples_validate_against_the_operations()
    {
        var directory = Path.Combine(RepoRoot.Value, "docs", "api", "examples", "contribution");
        var files = Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal).ToList();
        Assert.True(files.Count >= 6, "The worked examples are missing.");
        var operations = Operations().ToDictionary(o => o.Operation["operationId"]!.GetValue<string>(), StringComparer.Ordinal);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var example = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.False(string.IsNullOrWhiteSpace(example["title"]?.GetValue<string>()), $"{name} has no title.");
            var exchanges = example["exchanges"]!.AsArray();
            Assert.NotEmpty(exchanges);
            foreach (var exchange in exchanges)
            {
                var opId = exchange!["operationId"]!.GetValue<string>();
                Assert.True(operations.TryGetValue(opId, out var target), $"{name} uses the unknown operation {opId}.");
                var (templatePath, method, operation) = target;
                var where = $"{name}: {exchange["name"]} ({opId})";
                var request = exchange["request"]!.AsObject();
                Assert.Equal(method.ToUpperInvariant(), request["method"]!.GetValue<string>());
                var requestPath = request["path"]!.GetValue<string>();
                Assert.Matches(PathPattern(templatePath), requestPath);

                var headers = request["headers"]?.AsObject() ?? [];
                var authorization = headers["Authorization"]?.GetValue<string>();
                if (operation["security"] is not JsonArray { Count: 0 })
                {
                    Assert.True(authorization is not null, $"{where} sends no Authorization header.");
                }
                if (operation["x-metashare-write"]!.GetValue<bool>())
                {
                    var key = headers["Idempotency-Key"]?.GetValue<string>();
                    Assert.True(key is not null && OperationIdPattern().IsMatch(key), $"{where} is a write without a valid Idempotency-Key.");
                }
                if (request["body"] is { } requestBody)
                {
                    var schema = Resolve(operation["requestBody"]!)["content"]!["application/json"]!["schema"]!;
                    AssertValid(BuildSchema(schema), requestBody, $"request body of {where}");
                }

                var response = exchange["response"]!.AsObject();
                var status = response["status"]!.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var documented = operation["responses"]![status];
                Assert.True(documented is not null, $"{where} answers HTTP {status}, which the operation does not document.");
                var resolved = Resolve(documented!);
                if (response["body"] is { } responseBody)
                {
                    var schema = resolved["content"]!["application/json"]!["schema"]!;
                    AssertValid(BuildSchema(schema), responseBody, $"response body of {where}");
                    if (resolved["x-metashare-error-codes"] is JsonArray codes)
                    {
                        var code = responseBody["code"]!.GetValue<string>();
                        Assert.True(codes.Any(c => c!.GetValue<string>() == code), $"{where} answers {code}, which HTTP {status} does not list.");
                    }
                }
            }
        }
    }

    [Fact]
    public void Every_error_code_is_explained_in_the_guide()
    {
        var guide = File.ReadAllText(Path.Combine(RepoRoot.Value, "docs", "api", "contribution-v1.md"));
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        Collect(Contract.Value);
        Assert.NotEmpty(codes);
        var missing = codes.Where(c => !guide.Contains($"`{c}`", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"The guide does not explain: {string.Join(", ", missing)}");

        void Collect(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o)
                    {
                        if (key == "x-metashare-error-codes")
                        {
                            codes.UnionWith(value!.AsArray().Select(c => c!.GetValue<string>()));
                        }
                        else
                        {
                            Collect(value);
                        }
                    }
                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Collect(item);
                    }
                    break;
                default:
                    break;
            }
        }
    }

    [Fact]
    public void Examples_never_contain_a_key_in_the_real_format()
    {
        var directory = Path.Combine(RepoRoot.Value, "docs", "api");
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.False(RealKeyPattern().IsMatch(text), $"{Path.GetRelativePath(RepoRoot.Value, file)} contains a string in the real API key format.");
        }
    }

    private static int CheckContent(JsonObject content, string where)
    {
        var count = 0;
        foreach (var (mediaType, media) in content)
        {
            var schema = BuildSchema(media!["schema"]!);
            if (media["example"] is { } single)
            {
                AssertValid(schema, single, $"{mediaType} example of the {where}");
                count++;
            }
            foreach (var (name, example) in media["examples"]?.AsObject() ?? [])
            {
                AssertValid(schema, ExampleValue(example!), $"{mediaType} example {name} of the {where}");
                count++;
            }
        }
        return count;
    }

    private static IEnumerable<(string Path, string Method, JsonObject Operation)> Operations()
    {
        foreach (var (path, item) in Contract.Value["paths"]!.AsObject())
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                if (Methods.Contains(method))
                {
                    yield return (path, method, operation!.AsObject());
                }
            }
        }
    }

    /// <summary>Follows a local <c>$ref</c> such as <c>#/components/responses/Forbidden</c>.</summary>
    private static JsonObject Resolve(JsonNode node)
    {
        var current = node.AsObject();
        while (current["$ref"] is JsonValue reference)
        {
            var pointer = reference.GetValue<string>();
            Assert.StartsWith("#/", pointer, StringComparison.Ordinal);
            JsonNode? target = Contract.Value;
            foreach (var segment in pointer[2..].Split('/'))
            {
                target = target?[segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
            }
            current = target?.AsObject() ?? throw new InvalidOperationException($"The reference {pointer} does not resolve.");
        }
        return current;
    }

    private static JsonNode ExampleValue(JsonNode example)
    {
        var resolved = Resolve(example);
        return resolved["value"] ?? throw new InvalidOperationException("An example has no value.");
    }

    private static int _schemaCounter;

    /// <summary>
    /// Wraps a schema of the contract into a standalone 2020-12 schema whose <c>$defs</c> hold every component schema,
    /// so <c>#/components/schemas/X</c> references resolve.
    /// </summary>
    private static JsonSchema BuildSchema(JsonNode schema)
    {
        var defs = Components["schemas"]!.ToJsonString().Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal);
        var body = schema.ToJsonString().Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal);
        var root = JsonNode.Parse(body)!.AsObject();
        root["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        root["$id"] = $"https://contract.test/schema/{Interlocked.Increment(ref _schemaCounter)}";
        root["$defs"] = JsonNode.Parse(defs);
        return JsonSchema.FromText(root.ToJsonString(), NewBuildOptions());
    }

    private static BuildOptions NewBuildOptions() => new() { SchemaRegistry = new SchemaRegistry() };

    private static void AssertValid(JsonSchema schema, JsonNode instance, string where)
    {
        var result = schema.Evaluate(ToElement(instance), Strict);
        Assert.True(result.IsValid, $"The {where} does not validate: {Describe(result)}");
    }

    private static JsonElement ToElement(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    private static string Describe(EvaluationResults result) => string.Join("; ",
        (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
            .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation} ({d.EvaluationPath}): {e.Value}"))
            .Take(12));

    private static Regex PathPattern(string template) =>
        new("^" + BasePath + TemplateParameter().Replace(Regex.Escape(template), "[^/?]+") + @"(\?.*)?$", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\\\{[A-Za-z]+}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateParameter();

    [GeneratedRegex("^[A-Za-z0-9_-]{16,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationIdPattern();

    [GeneratedRegex("mshr_[a-z0-9]{16}_[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex RealKeyPattern();
}
