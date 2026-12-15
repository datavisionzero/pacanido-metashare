using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Metashare.Server.Features.Images;

/// <summary>An object as listed or inspected: its key without the configured prefix, size, and entity tag.</summary>
public sealed record StoredObjectInfo(string Key, long Size, string? ETag);

/// <summary>An open object body. Dispose it to release the connection.</summary>
public sealed class StoredObject(Stream content, long? length, string? etag, IDisposable owner) : IAsyncDisposable
{
    public Stream Content { get; } = content;

    public long? Length { get; } = length;

    public string? ETag { get; } = etag;

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync();
        owner.Dispose();
    }
}

/// <summary>
/// A failed storage operation. <see cref="Code"/> is the S3 error code or <c>unreachable</c>; it never carries the
/// provider's message, which can echo the access key.
/// </summary>
public sealed class ObjectStorageException : Exception
{
    public ObjectStorageException(string code, int? status, Exception? inner = null)
        : base($"The object storage operation failed with {code}.", inner)
    {
        Code = code;
        Status = status;
    }

    public ObjectStorageException()
        : this("unknown", (int?)null)
    {
    }

    public ObjectStorageException(string message)
        : base(message) => Code = "unknown";

    public ObjectStorageException(string message, Exception innerException)
        : base(message, innerException) => Code = "unknown";

    public string Code { get; }

    public int? Status { get; }
}

/// <summary>
/// The only operations Metashare needs from object storage: upload, read, inspect, delete, and list by prefix. Keys
/// are relative to the configured prefix.
/// </summary>
public interface IObjectStorage
{
    Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken);

    /// <summary>Opens an object for streaming, or returns null when it does not exist.</summary>
    Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken);

    Task<StoredObjectInfo?> HeadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes an object. Deleting a missing object succeeds.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);

    IAsyncEnumerable<StoredObjectInfo> ListAsync(string prefix, CancellationToken cancellationToken);

    /// <summary>The HTTP status of an unsigned read of the object, to prove that the bucket refuses anonymous access.</summary>
    Task<int> AnonymousReadStatusAsync(string key, CancellationToken cancellationToken);
}

/// <summary>
/// A small S3 client with AWS Signature Version 4 over <see cref="HttpClient"/> (decision record 0017). It uses only
/// PutObject, GetObject, HeadObject, DeleteObject, and ListObjectsV2, never multipart uploads, presigned URLs,
/// checksums beyond the signed payload hash, or provider extensions. Signatures use the system clock, never the
/// application's <see cref="TimeProvider"/>, because providers reject skewed request times. Every outcome is reported to
/// <see cref="ObjectStorageHealth"/>. Nothing here logs: request URLs carry keys and the Authorization header the
/// access key.
/// </summary>
public sealed class S3ObjectStorage(ObjectStorageOptions options, HttpClient http, ObjectStorageHealth health) : IObjectStorage
{
    private const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    public async Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, ObjectUri(key));
        var body = new ReadOnlyMemoryContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        body.Headers.ContentLength = content.Length;
        request.Content = body;
        using var response = await SendAsync(request, Convert.ToHexStringLower(SHA256.HashData(content.Span)), HttpCompletionOption.ResponseContentRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ObjectUri(key));
        HttpResponseMessage? response = null;
        try
        {
            response = await SendAsync(request, EmptyPayloadHash, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
            await EnsureSuccessAsync(response, cancellationToken);
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var owner = response;
            response = null;
            request = null;
            return new StoredObject(stream, owner.Content.Headers.ContentLength, owner.Headers.ETag?.Tag, owner);
        }
        finally
        {
            response?.Dispose();
            request?.Dispose();
        }
    }

    public async Task<StoredObjectInfo?> HeadAsync(string key, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, ObjectUri(key));
        using var response = await SendAsync(request, EmptyPayloadHash, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, cancellationToken);
        return new StoredObjectInfo(key, response.Content.Headers.ContentLength ?? 0, response.Headers.ETag?.Tag);
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, ObjectUri(key));
        using var response = await SendAsync(request, EmptyPayloadHash, HttpCompletionOption.ResponseContentRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async IAsyncEnumerable<StoredObjectInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? continuation = null;
        do
        {
            var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["list-type"] = "2",
                ["prefix"] = options.Prefix + prefix,
            };
            if (continuation is not null)
            {
                query["continuation-token"] = continuation;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, BucketUri(SigV4.CanonicalQuery(query)));
            using var response = await SendAsync(request, EmptyPayloadHash, HttpCompletionOption.ResponseContentRead, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            XDocument document;
            try
            {
                document = XDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            }
            catch (XmlException ex)
            {
                throw Failed(new ObjectStorageException("invalid_response", (int)response.StatusCode, ex));
            }
            var root = document.Root!;
            foreach (var entry in root.Elements().Where(e => e.Name.LocalName == "Contents"))
            {
                var key = Child(entry, "Key") ?? "";
                // Some providers list folder markers ("images/ab/") as entries. Metashare never writes keys ending in a
                // slash, so they are not objects to read, count, or sweep.
                if (!key.StartsWith(options.Prefix, StringComparison.Ordinal) || key.EndsWith('/'))
                {
                    continue;
                }
                var size = long.TryParse(Child(entry, "Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
                yield return new StoredObjectInfo(key[options.Prefix.Length..], size, Child(entry, "ETag"));
            }
            continuation = string.Equals(Child(root, "IsTruncated"), "true", StringComparison.OrdinalIgnoreCase) ? Child(root, "NextContinuationToken") : null;
        }
        while (continuation is not null);
    }

    public async Task<int> AnonymousReadStatusAsync(string key, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ObjectUri(key));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return (int)response.StatusCode;
        }
        catch (HttpRequestException ex)
        {
            throw Failed(new ObjectStorageException("unreachable", null, ex));
        }
    }

    private Uri ObjectUri(string key) => options.PathStyle
        ? new Uri(options.Endpoint, $"{options.Bucket}/{SigV4.EncodePath(options.Prefix + key)}")
        : new Uri(VirtualHostRoot(), SigV4.EncodePath(options.Prefix + key));

    private Uri BucketUri(string query) => options.PathStyle
        ? new Uri(options.Endpoint, $"{options.Bucket}?{query}")
        : new Uri(VirtualHostRoot(), $"?{query}");

    private Uri VirtualHostRoot()
    {
        var builder = new UriBuilder(options.Endpoint) { Host = $"{options.Bucket}.{options.Endpoint.Host}", Path = "/" };
        return builder.Uri;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string payloadHash, HttpCompletionOption completion, CancellationToken cancellationToken)
    {
        SigV4.Sign(request, options.Region, options.AccessKey, options.SecretKey, payloadHash, DateTimeOffset.UtcNow);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, completion, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw Failed(new ObjectStorageException("unreachable", null, ex));
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failed(new ObjectStorageException("timeout", null, ex));
        }
        if ((int)response.StatusCode < 500)
        {
            health.Succeeded();
        }
        return response;
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        var code = "http_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        if (response.Content.Headers.ContentLength is null or < 65536)
        {
            try
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                if (text.Length > 0 && XDocument.Parse(text).Root is { } root && Child(root, "Code") is { Length: > 0 and <= 64 } s3Code
                    && s3Code.All(char.IsAsciiLetterOrDigit))
                {
                    code = s3Code;
                }
            }
            catch (XmlException)
            {
                // The status code alone describes the failure.
            }
        }
        throw Failed(new ObjectStorageException(code, (int)response.StatusCode));
    }

    private ObjectStorageException Failed(ObjectStorageException ex)
    {
        health.Failed(ex.Code);
        return ex;
    }

    private static string? Child(XElement element, string name) => element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
}

/// <summary>AWS Signature Version 4 for S3 requests with a signed payload hash.</summary>
internal static class SigV4
{
    public const string Algorithm = "AWS4-HMAC-SHA256";

    /// <summary>Adds <c>x-amz-date</c>, <c>x-amz-content-sha256</c>, and <c>Authorization</c> to the request.</summary>
    public static void Sign(HttpRequestMessage request, string region, string accessKey, string secretKey, string payloadHash, DateTimeOffset now)
    {
        var uri = request.RequestUri!;
        var amzDate = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = amzDate[..8];
        request.Headers.Remove("x-amz-date");
        request.Headers.Remove("x-amz-content-sha256");
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        var host = uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonical = string.Join('\n',
            request.Method.Method,
            uri.AbsolutePath,
            uri.Query.TrimStart('?'),
            $"host:{host}",
            $"x-amz-content-sha256:{payloadHash}",
            $"x-amz-date:{amzDate}",
            "",
            signedHeaders,
            payloadHash);
        var scope = $"{date}/{region}/s3/aws4_request";
        var stringToSign = string.Join('\n', Algorithm, amzDate, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var key = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), date), region), "s3"), "aws4_request");
        var signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(stringToSign)));
        request.Headers.TryAddWithoutValidation("Authorization", $"{Algorithm} Credential={accessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }

    /// <summary>Encodes each path segment with the S3 rules: everything except unreserved characters, keeping slashes.</summary>
    public static string EncodePath(string key) => string.Join('/', key.Split('/').Select(Encode));

    /// <summary>A query string in canonical order and encoding, so the request URL and the signature agree.</summary>
    public static string CanonicalQuery(SortedDictionary<string, string> query) =>
        string.Join('&', query.Select(p => $"{Encode(p.Key)}={Encode(p.Value)}"));

    public static string Encode(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
