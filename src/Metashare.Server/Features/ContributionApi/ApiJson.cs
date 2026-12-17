using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Metashare.Core.Errors;
using Metashare.Core.Security;

namespace Metashare.Server.Features.ContributionApi;

/// <summary>
/// JSON handling of the Contribution API. Bodies are read with a 1 MiB cap and strict envelopes: malformed JSON, a
/// wrong type, or an unknown member of a request envelope is 400 <c>invalid_request</c>. Unknown fields inside a record
/// document are left to the shared validation, which reports them per field. Every write's payload digest is the
/// SHA-256 of the canonical JSON (members sorted, insignificant whitespace removed).
/// </summary>
public static class ApiJson
{
    public const int MaxRequestBytes = 1024 * 1024;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions StrictOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        AllowTrailingCommas = false,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static IResult Result(object? value, int status = StatusCodes.Status200OK) => Results.Json(value, Options, statusCode: status);

    /// <summary>Reads the raw body with the 1 MiB cap of JSON requests.</summary>
    public static async Task<byte[]> ReadBytesAsync(HttpRequest request, int limit, string tooLargeCode, string tooLargeMessage, CancellationToken cancellationToken)
    {
        if (request.ContentLength is { } length && length > limit)
        {
            throw new MetashareException(ErrorKind.TooLarge, tooLargeCode, tooLargeMessage);
        }
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                throw new MetashareException(ErrorKind.TooLarge, tooLargeCode, tooLargeMessage);
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>The parsed request envelope and the digest of its canonical form. An empty body reads as <paramref name="empty"/>.</summary>
    public static async Task<(T Body, string Digest)> ReadAsync<T>(HttpContext http, T? empty = null, bool includeErrorPath = true)
        where T : class
    {
        var bytes = await ReadBytesAsync(http.Request, MaxRequestBytes, "request_too_large",
            "The request body exceeds 1 MiB. Split the proposal or send fewer items.", http.RequestAborted);
        if (bytes.Length == 0 && empty is not null)
        {
            return (empty, Digest(new JsonObject()));
        }
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = 64, AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            throw Invalid("The request body is not valid JSON.");
        }
        if (node is not JsonObject)
        {
            throw Invalid("The request body must be a JSON object.");
        }
        T? body;
        try
        {
            body = node.Deserialize<T>(StrictOptions);
        }
        catch (JsonException ex)
        {
            throw Invalid(includeErrorPath && ex.Path is { Length: > 1 } path
                ? $"The request member {path.TrimStart('$', '.')} is unknown or has the wrong type."
                : "The request body has an unknown member or a member of the wrong type.");
        }
        return (body ?? throw Invalid("The request body must be a JSON object."), Digest(node));
    }

    /// <summary>SHA-256 of the canonical JSON of a node.</summary>
    public static string Digest(JsonNode? node)
    {
        var canonical = Encoding.UTF8.GetBytes(Canonical(node));
        return Secrets.Base64Url(SHA256.HashData(canonical));
    }

    public static string Digest(ReadOnlySpan<byte> bytes) => Secrets.Base64Url(SHA256.HashData(bytes));

    public static string Canonical(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    public static MetashareException Invalid(string message) => new(ErrorKind.BadRequest, "invalid_request", message);

    private static void Write(StringBuilder builder, JsonNode? node)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                break;
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }
                    first = false;
                    builder.Append(JsonSerializer.Serialize(key));
                    builder.Append(':');
                    Write(builder, value);
                }
                builder.Append('}');
                break;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(',');
                    }
                    Write(builder, array[i]);
                }
                builder.Append(']');
                break;
            default:
                builder.Append(node.ToJsonString());
                break;
        }
    }
}
