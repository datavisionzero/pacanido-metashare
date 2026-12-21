using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace Metashare.Server.Tests.Contracts;

/// <summary>
/// The API documentation published with each release (decision record 0024): every JSON file parses, the Metadata
/// Source examples validate against the pinned pacanido contract, the guides and the web app link only to files that
/// exist, the release build ships the folder, and the files this record owns contain no key-shaped secrets and no
/// hash that could belong to a real file. The Contribution API contract and its examples have their own test
/// (<see cref="ContributionContractTests"/>).
/// </summary>
public sealed partial class ApiDocumentationTests
{
    private const string PacanidoCommit = "8ce9300a5d618ad9a75e8eccdd2ea29325dc25c2";
    private const string SourceBase = "https://source.test/contracts/";

    private static readonly EvaluationOptions Strict = new() { OutputFormat = OutputFormat.List };

    /// <summary>All first-party guides published under /api-docs/.</summary>
    private static readonly string[] Guides = ["integration-guide.md", "metadata-source.md", "contribution-v1.md"];

    /// <summary>The examples the vision requires, by the file the integration guide names for each.</summary>
    private static readonly string[] RequiredExamples =
    [
        "examples/source/01-read-only-connection.json",
        "examples/source/02-batch-mixed-results.json",
        "examples/source/03-video-without-hash.json",
        "examples/source/04-daily-allowance.json",
        "examples/source/05-hash-index.json",
        "examples/contribution/08-video-without-hash.json",
        "examples/contribution/01-m4-08-workflow.json",
        "examples/contribution/02-idempotent-retry.json",
    ];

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

    private static string ApiDocs => Path.Combine(RepoRoot.Value, "docs", "api");

    private static string Vendor => Path.Combine(ApiDocs, "vendor", $"pacanido-{PacanidoCommit}");

    private static readonly Lazy<JsonObject> SourceContract = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Vendor, "contracts", "metadata-source-v1.json")))!.AsObject());

    [Fact]
    public void Every_JSON_file_of_the_documentation_parses()
    {
        var files = Directory.GetFiles(ApiDocs, "*.json", SearchOption.AllDirectories);
        Assert.True(files.Length >= 10, "The documentation has too few JSON files.");
        foreach (var file in files)
        {
            try
            {
                using var _ = JsonDocument.Parse(File.ReadAllText(file));
            }
            catch (JsonException ex)
            {
                Assert.Fail($"{Path.GetRelativePath(ApiDocs, file)} is not valid JSON: {ex.Message}");
            }
        }
    }

    [Fact]
    public void Source_examples_validate_against_the_pinned_contract()
    {
        var files = SourceExampleFiles();
        Assert.True(files.Count >= 5, "The source examples are missing.");
        var operations = SourceOperations().ToDictionary(o => o.Operation["operationId"]!.GetValue<string>(), StringComparer.Ordinal);
        var guide = File.ReadAllText(Path.Combine(ApiDocs, "metadata-source.md"));
        var checkedBodies = 0;

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var example = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Assert.False(string.IsNullOrWhiteSpace(example["title"]?.GetValue<string>()), $"{name} has no title.");
            Assert.False(string.IsNullOrWhiteSpace(example["description"]?.GetValue<string>()), $"{name} has no description.");
            var exchanges = example["exchanges"]!.AsArray();
            Assert.NotEmpty(exchanges);
            foreach (var exchange in exchanges)
            {
                var opId = exchange!["operationId"]!.GetValue<string>();
                var where = $"{name}: {exchange["name"]} ({opId})";
                Assert.True(operations.TryGetValue(opId, out var target), $"{where} uses an unknown operation.");
                var (template, method, operation) = target;

                var request = exchange["request"]!.AsObject();
                Assert.Equal(method.ToUpperInvariant(), request["method"]!.GetValue<string>());
                Assert.Matches(PathPattern(template), request["path"]!.GetValue<string>());

                var response = exchange["response"]!.AsObject();
                var status = response["status"]!.GetValue<int>();
                var statusText = status.ToString(CultureInfo.InvariantCulture);
                var headers = request["headers"]?.AsObject() ?? [];
                if (status != 401)
                {
                    Assert.True(headers["Authorization"] is not null, $"{where} sends no Authorization header.");
                }

                if (request["body"] is { } requestBody && exchange["requestConformsToContract"]?.GetValue<bool>() != false)
                {
                    var schema = operation["requestBody"]!["content"]!["application/json"]!["schema"]!;
                    AssertValid(BuildSourceSchema(schema), requestBody, $"request body of {where}");
                    checkedBodies++;
                }

                var documented = operation["responses"]![statusText];
                Assert.True(documented is not null, $"{where} answers HTTP {status}, which the contract does not list.");
                var body = response["body"];
                Assert.True(body is not null, $"{where} has no response body.");
                if (documented!["content"]?["application/json"]?["schema"] is { } responseSchema)
                {
                    AssertValid(BuildSourceSchema(responseSchema), body!, $"response body of {where}");
                    checkedBodies++;
                }
                else
                {
                    // Metashare's error body: a stable code that the source guide explains, and a message.
                    var code = body!["code"]?.GetValue<string>();
                    Assert.False(string.IsNullOrEmpty(body["message"]?.GetValue<string>()), $"{where} has no error message.");
                    Assert.True(code is not null && guide.Contains($"`{code}`", StringComparison.Ordinal),
                        $"{where} answers {code}, which docs/api/metadata-source.md does not explain.");
                }

                var responseHeaders = response["headers"]?.AsObject() ?? [];
                if (status == 401)
                {
                    Assert.Equal("Bearer", responseHeaders["WWW-Authenticate"]?.GetValue<string>());
                    Assert.Null(responseHeaders["X-RateLimit-Limit"]);
                }
                else
                {
                    foreach (var header in new[] { "X-RateLimit-Limit", "X-RateLimit-Remaining", "X-RateLimit-Reset" })
                    {
                        var value = responseHeaders[header]?.GetValue<string>();
                        Assert.True(value is not null && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _),
                            $"{where} lacks a numeric {header} header.");
                    }
                    var reset = long.Parse(responseHeaders["X-RateLimit-Reset"]!.GetValue<string>(), CultureInfo.InvariantCulture);
                    Assert.True(reset % 86_400 == 0, $"{where}: X-RateLimit-Reset must be a midnight UTC in Unix seconds.");
                }
                if (status == 429)
                {
                    Assert.Matches("^[1-9][0-9]*$", responseHeaders["Retry-After"]?.GetValue<string>() ?? "");
                }
            }
        }
        Assert.True(checkedBodies >= 15, $"Only {checkedBodies} bodies were validated.");
    }

    [Fact]
    public void Index_example_carries_cursors_through_a_snapshot_fetch_confidence_change_and_deletion()
    {
        Assert.Equal("1.0.0-draft.9", SourceContract.Value["info"]!["version"]!.GetValue<string>());
        var file = Path.Combine(ApiDocs, "examples", "source", "05-hash-index.json");
        var exchanges = JsonNode.Parse(File.ReadAllText(file))!["exchanges"]!.AsArray();
        JsonNode Reply(int i) => exchanges[i]!["response"]!["body"]!;
        JsonNode Request(int i) => exchanges[i]!["request"]!["body"]!;
        Assert.Equal("hashIndex", Assert.Single(Reply(0)["syncCollections"]!.AsArray())!.GetValue<string>());
        Assert.Contains("sync", Reply(0)["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Contains("videoFetch", Reply(0)["capabilities"]!.AsArray().Select(c => c!.GetValue<string>()));

        var first = Reply(1)["items"]![0]!;
        var indexSchema = BuildSourceSchema(SourceContract.Value["components"]!["schemas"]!["HashIndexRecord"]!);
        AssertValid(indexSchema, first, "first index item");
        var omitted = first.DeepClone();
        Assert.True(omitted["versions"]![0]!.AsObject().Remove("confidence"));
        AssertValid(indexSchema, omitted, "an older index item without explicit confidence");
        Assert.Equal("probable", first["versions"]![0]!["confidence"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(first["id"], Request(3)["id"]));
        Assert.True(JsonNode.DeepEquals(first["id"], Reply(3)["video"]!["id"]));
        Assert.True(JsonNode.DeepEquals(omitted["versions"], Reply(3)["versions"]));

        Assert.Null(Request(1)["cursor"]);
        foreach (var (page, next) in new[] { (1, 2), (2, 4), (4, 5), (5, 6), (6, 7) })
        {
            var token = Reply(page)["nextCursor"] ?? Reply(page)["checkpoint"];
            Assert.NotNull(token);
            Assert.True(JsonNode.DeepEquals(token, Request(next)["cursor"]));
        }
        Assert.Equal("changes", Reply(4)["mode"]!.GetValue<string>());
        omitted["versions"]![0]!["confidence"] = "exact";
        Assert.True(JsonNode.DeepEquals(omitted, Reply(4)["items"]![0]));
        Assert.True(JsonNode.DeepEquals(Reply(2)["items"]![0]!["id"], Reply(5)["deleted"]![0]));
        Assert.Empty(Reply(6)["items"]!.AsArray());
        Assert.Empty(Reply(6)["deleted"]!.AsArray());
        Assert.Equal(410, exchanges[7]!["response"]!["status"]!.GetValue<int>());
    }

    [Fact]
    [Trait("Case", "MF4-01")]
    public void Guides_link_only_to_files_and_headings_that_exist()
    {
        foreach (var guide in Guides)
        {
            var text = File.ReadAllText(Path.Combine(ApiDocs, guide));
            foreach (Match link in MarkdownLink().Matches(text))
            {
                var target = link.Groups[1].Value;
                if (target.StartsWith("http", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    continue;
                }
                var hash = target.IndexOf('#', StringComparison.Ordinal);
                var file = hash < 0 ? target : target[..hash];
                var anchor = hash < 0 ? null : target[(hash + 1)..];
                var path = file.Length == 0 ? Path.Combine(ApiDocs, guide) : Path.GetFullPath(Path.Combine(ApiDocs, file));
                Assert.True(path.StartsWith(ApiDocs + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && Path.GetExtension(path) is ".md" or ".json",
                    $"{guide} links to {target}, which a share does not serve under /api-docs/.");
                Assert.True(File.Exists(path), $"{guide} links to {target}, which does not exist.");
                if (anchor is not null && path.EndsWith(".md", StringComparison.Ordinal))
                {
                    Assert.True(Headings(File.ReadAllText(path)).Contains(anchor), $"{guide} links to the missing heading {target}.");
                }
            }
        }
    }

    [Fact]
    [Trait("Case", "MF4-03")]
    public void The_installation_commands_use_the_documented_clients_and_the_tested_server()
    {
        var guide = File.ReadAllText(Path.Combine(ApiDocs, "integration-guide.md"));
        var readme = File.ReadAllText(Path.Combine(RepoRoot.Value, "README.md"));
        var plan = File.ReadAllText(Path.Combine(RepoRoot.Value, "docs", "Implementation-Plan.md")).ReplaceLineEndings("\n");
        var compatibility = plan.Split("### Pacanido compatibility\n", 2)[1].Split("\n## ", 2)[0];
        var build = File.ReadAllLines(Path.Combine(RepoRoot.Value, "scripts", "build-pacanido-client.sh"));
        var server = Assert.Single(build, line => line.StartsWith("COMMIT=", StringComparison.Ordinal)).Split('"')[1];
        Check("pacanido", "https://github.com/datavisionzero/pacanido/commit/", server);
        const string editorUrl = "https://gitlab.com/pacanido/pacanido-editor/-/commit/";
        var links = MarkdownLink().Matches(compatibility).Select(m => m.Groups[1].Value);
        var editor = Assert.Single(links, link => link.StartsWith(editorUrl, StringComparison.Ordinal))[editorUrl.Length..];
        Check("pacanido-editor", editorUrl, editor);

        void Check(string directory, string url, string revision)
        {
            Assert.Matches("^[0-9a-f]{40}$", revision);
            Assert.Contains(url + revision, compatibility, StringComparison.Ordinal);
            Assert.Contains(url + revision, readme, StringComparison.Ordinal);
            Assert.Contains(url + revision, guide, StringComparison.Ordinal);
            Assert.Contains($"git -C {directory} checkout --detach {revision}", guide, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// M7-09: the vision and the integration guide state the same minimum deprecation period (decision record 0034 #1):
    /// no guarantee before Metashare 1.0.0, then at least one full minor release between announcement and removal.
    /// </summary>
    [Fact]
    [Trait("Case", "M7-09")]
    public void The_vision_and_the_integration_guide_state_the_same_deprecation_period()
    {
        var vision = Collapse(File.ReadAllText(Path.Combine(RepoRoot.Value, "Vision.md")));
        var guide = Collapse(File.ReadAllText(Path.Combine(ApiDocs, "integration-guide.md")));
        foreach (var rule in new[]
        {
            "Before Metashare 1.0.0",
            "can be removed as soon as its replacement exists, even in the release that announces the deprecation.",
            "at least one full minor release lies between the announcement and the removal.",
            "a part announced as deprecated in 1.3.0 still works in 1.4.0 and is removed in 1.5.0 at the earliest.",
        })
        {
            Assert.Contains(rule, vision, StringComparison.Ordinal);
            Assert.Contains(rule, guide, StringComparison.Ordinal);
        }

        static string Collapse(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void The_integration_guide_names_every_required_example_and_every_published_example()
    {
        var guide = File.ReadAllText(Path.Combine(ApiDocs, "integration-guide.md"));
        var linked = MarkdownLink().Matches(guide).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        foreach (var example in RequiredExamples)
        {
            Assert.Contains(example, linked);
            Assert.True(File.Exists(Path.Combine(ApiDocs, example)), $"{example} does not exist.");
        }
        foreach (var file in Directory.GetFiles(Path.Combine(ApiDocs, "examples"), "*.json", SearchOption.AllDirectories))
        {
            Assert.Contains(Path.GetRelativePath(ApiDocs, file).Replace(Path.DirectorySeparatorChar, '/'), linked);
        }
        foreach (var header in new[] { "X-RateLimit-Limit", "X-RateLimit-Remaining", "X-RateLimit-Reset", "Retry-After" })
        {
            Assert.Contains($"`{header}`", guide, StringComparison.Ordinal);
        }
        Assert.Contains("## Versions and deprecation", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void The_web_app_links_only_to_published_documentation()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot.Value, "web", "src", "screens", "account", "apiDocs.ts"));
        Assert.Contains($"const PACANIDO_COMMIT = '{PacanidoCommit}';", source, StringComparison.Ordinal);
        var links = WebDocLink().Matches(source).Select(m => m.Groups[1].Value.Replace("${PACANIDO_COMMIT}", PacanidoCommit, StringComparison.Ordinal)).ToList();
        Assert.True(links.Count >= 5, "The web app links too few documentation files.");
        foreach (var link in links)
        {
            Assert.True(File.Exists(Path.Combine(ApiDocs, link)), $"The web app links /api-docs/{link}, which does not exist.");
        }
    }

    [Fact]
    public void The_release_build_ships_the_documentation_at_api_docs()
    {
        var dockerfile = File.ReadAllText(Path.Combine(RepoRoot.Value, "Dockerfile"));
        var webStage = dockerfile[dockerfile.IndexOf(" AS web", StringComparison.Ordinal)..dockerfile.IndexOf(" AS restore", StringComparison.Ordinal)];
        var copy = webStage.IndexOf("COPY docs/api/ /src/docs/api/", StringComparison.Ordinal);
        Assert.True(copy >= 0 && copy < webStage.IndexOf("RUN npm run build", StringComparison.Ordinal),
            "The Dockerfile's web stage must copy docs/api/ before building.");
        Assert.Contains("COPY --from=web /src/web/dist /app/wwwroot", dockerfile[dockerfile.IndexOf(" AS release", StringComparison.Ordinal)..], StringComparison.Ordinal);

        var dockerignore = File.ReadAllLines(Path.Combine(RepoRoot.Value, ".dockerignore"));
        Assert.Contains("!docs/api/", dockerignore);

        var vite = File.ReadAllText(Path.Combine(RepoRoot.Value, "web", "vite.config.ts"));
        Assert.Contains("new URL('../docs/api', import.meta.url)", vite, StringComparison.Ordinal);
        Assert.Contains("path.join(outDir, 'api-docs')", vite, StringComparison.Ordinal);
        Assert.Contains("apiDocs()", vite, StringComparison.Ordinal);
    }

    [Fact]
    public void Owned_documentation_holds_placeholder_keys_and_synthetic_hashes_only()
    {
        var owned = Guides.Select(g => Path.Combine(ApiDocs, g)).Concat(SourceExampleFiles()).ToList();
        foreach (var file in owned)
        {
            var name = Path.GetRelativePath(ApiDocs, file);
            var text = File.ReadAllText(file);
            Assert.False(RealKey().IsMatch(text), $"{name} contains a key in the real format.");
            foreach (Match bearer in BearerValue().Matches(text))
            {
                var value = bearer.Groups[1].Value;
                Assert.True(value.StartsWith("mshr_EXAMPLE_", StringComparison.Ordinal) || value.StartsWith('<'),
                    $"{name} must use a placeholder bearer key.");
            }
            foreach (Match hash in HexHash().Matches(text))
            {
                Assert.True(hash.Value.StartsWith("00000000", StringComparison.Ordinal),
                    $"{name} contains a hash that does not start with eight zeros and could belong to a real file.");
            }
        }

        // The rest of the documentation outside the vendored upstream files holds no key in the real format either.
        foreach (var file in Directory.GetFiles(ApiDocs, "*", SearchOption.AllDirectories)
                     .Where(f => !f.StartsWith(Path.Combine(ApiDocs, "vendor"), StringComparison.Ordinal)))
        {
            Assert.False(RealKey().IsMatch(File.ReadAllText(file)), $"{Path.GetRelativePath(ApiDocs, file)} contains a key in the real format.");
        }
    }

    private static List<string> SourceExampleFiles() =>
        [.. Directory.GetFiles(Path.Combine(ApiDocs, "examples", "source"), "*.json").Order(StringComparer.Ordinal)];

    private static IEnumerable<(string Path, string Method, JsonObject Operation)> SourceOperations()
    {
        foreach (var (path, item) in SourceContract.Value["paths"]!.AsObject())
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                if (operation is JsonObject op && op["operationId"] is not null)
                {
                    yield return (path, method, op);
                }
            }
        }
    }

    private static int _schemaCounter;

    /// <summary>
    /// A standalone 2020-12 schema for a schema of the pinned contract. Component references become <c>$defs</c>, and
    /// the relative references to the shared sidecar schema resolve to a copy registered next to it.
    /// </summary>
    private static JsonSchema BuildSourceSchema(JsonNode schema)
    {
        var registry = new SchemaRegistry();
        var options = new BuildOptions { SchemaRegistry = registry };
        var sidecar = JsonNode.Parse(File.ReadAllText(Path.Combine(Vendor, "contracts", "sidecar-v1.schema.json")))!.AsObject();
        sidecar["$id"] = SourceBase + "sidecar-v1.schema.json";
        JsonSchema.FromText(sidecar.ToJsonString(), options);

        var defs = SourceContract.Value["components"]!["schemas"]!.ToJsonString().Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal);
        var root = JsonNode.Parse(schema.ToJsonString().Replace("\"#/components/schemas/", "\"#/$defs/", StringComparison.Ordinal))!.AsObject();
        root["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        root["$id"] = $"{SourceBase}example-{Interlocked.Increment(ref _schemaCounter)}.json";
        root["$defs"] = JsonNode.Parse(defs);
        return JsonSchema.FromText(root.ToJsonString(), options);
    }

    private static void AssertValid(JsonSchema schema, JsonNode instance, string where)
    {
        var result = schema.Evaluate(JsonDocument.Parse(instance.ToJsonString()).RootElement.Clone(), Strict);
        Assert.True(result.IsValid, $"The {where} does not validate: " + string.Join("; ",
            (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation} ({d.EvaluationPath}): {e.Value}"))
                .Take(12)));
    }

    /// <summary>GitHub-style anchors of a Markdown file's headings.</summary>
    private static HashSet<string> Headings(string markdown) =>
        [.. markdown.Split('\n')
            .Where(line => line.StartsWith('#'))
            .Select(line => line.TrimStart('#').Trim().ToLowerInvariant())
            .Select(title => AnchorJunk().Replace(title, "").Replace(' ', '-'))];

    private static Regex PathPattern(string template) =>
        new("^/api" + TemplateParameter().Replace(Regex.Escape(template), "[^/?]+") + "$", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\\\{[A-Za-z]+}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateParameter();

    [GeneratedRegex(@"\]\(([^)\s]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"[^a-z0-9 \-_]", RegexOptions.CultureInvariant)]
    private static partial Regex AnchorJunk();

    [GeneratedRegex(@"\$\{API_DOCS_BASE\}([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex WebDocLink();

    [GeneratedRegex("mshr_[a-z0-9]{16}_[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex RealKey();

    [GeneratedRegex(@"Bearer ([^\s""`]+)", RegexOptions.CultureInvariant)]
    private static partial Regex BearerValue();

    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9a-f]{16}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex HexHash();
}
