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

    /// <summary>
    /// Lists the objects below a prefix with ListObjectsV2, tolerating what basic S3-compatible providers return:
    /// any or no XML namespace; missing <c>KeyCount</c>, <c>Size</c>, <c>ETag</c>, or <c>IsTruncated</c>; a V1 response
    /// with <c>NextMarker</c> or none, continued after the last key; URL-encoded keys; keys with a leading slash; folder
    /// markers ending in <c>/</c>; and providers that list one folder level only, whose subfolders (folder markers or
    /// <c>CommonPrefixes</c>) are listed in turn unless the listing already covered them. Only keys below the requested
    /// prefix are ever returned, each once, so a provider that ignores the prefix cannot widen a cleanup.
    /// </summary>
    public async IAsyncEnumerable<StoredObjectInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var root = options.Prefix + prefix;
        var folders = new Queue<string>([root]);
        var queued = new HashSet<string>(StringComparer.Ordinal) { root };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Every folder that holds at least one listed key, so a subfolder the provider already listed is not listed again.
        var covered = new HashSet<string>(StringComparer.Ordinal);
        while (folders.TryDequeue(out var folder))
        {
            var subfolders = new List<string>();
            await foreach (var entry in ListFolderAsync(folder, cancellationToken))
            {
                if (!entry.Key.StartsWith(folder, StringComparison.Ordinal))
                {
                    continue;
                }
                if (entry.IsFolder)
                {
                    subfolders.Add(entry.Key);
                    continue;
                }
                if (!seen.Add(entry.Key))
                {
                    continue;
                }
                for (var slash = entry.Key.IndexOf('/', root.Length); slash >= 0; slash = entry.Key.IndexOf('/', slash + 1))
                {
                    covered.Add(entry.Key[..(slash + 1)]);
                }
                yield return new StoredObjectInfo(entry.Key[options.Prefix.Length..], entry.Size, entry.ETag);
            }
            foreach (var subfolder in subfolders)
            {
                if (subfolder.Length > folder.Length && !covered.Contains(subfolder) && queued.Add(subfolder))
                {
                    folders.Enqueue(subfolder);
                }
            }
        }
    }

    internal sealed record ListedEntry(string Key, long Size, string? ETag, bool IsFolder);

    /// <summary>All pages of one listing request, with keys decoded and folders marked.</summary>
    private async IAsyncEnumerable<ListedEntry> ListFolderAsync(string folder, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        (string Name, string Value)? next = null;
        var previous = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["list-type"] = "2",
                ["prefix"] = folder,
            };
            if (next is { } continuation)
            {
                query[continuation.Name] = continuation.Value;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, BucketUri(SigV4.CanonicalQuery(query)));
            using var response = await SendAsync(request, EmptyPayloadHash, HttpCompletionOption.ResponseContentRead, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var page = ParseListing(await response.Content.ReadAsStringAsync(cancellationToken), folder);
            if (page is null)
            {
                throw Failed(new ObjectStorageException("invalid_response", (int)response.StatusCode));
            }
            foreach (var entry in page.Entries)
            {
                yield return entry;
            }
            if (page.Next is null)
            {
                yield break;
            }
            if (!previous.Add(page.Next.Value.Name + "\n" + page.Next.Value.Value))
            {
                // A provider that repeats a page would otherwise loop forever.
                throw Failed(new ObjectStorageException("invalid_response", (int)response.StatusCode));
            }
            next = page.Next;
        }
    }

    internal sealed record ListingPage(IReadOnlyList<ListedEntry> Entries, (string Name, string Value)? Next);

    /// <summary>
    /// Reads one ListObjectsV2 or V1 response. Returns null for a response that is not a listing. <c>Next</c> names the
    /// query parameter and value of the following page, or is null on the last page.
    /// </summary>
    internal static ListingPage? ParseListing(string xml, string folder)
    {
        XElement root;
        try
        {
            root = XDocument.Parse(xml).Root!;
        }
        catch (XmlException)
        {
            return null;
        }
        if (root.Name.LocalName is not ("ListBucketResult" or "ListBucketResultV2"))
        {
            return null;
        }
        var urlEncoded = string.Equals(Child(root, "EncodingType"), "url", StringComparison.OrdinalIgnoreCase);
        string Decode(string value)
        {
            var key = urlEncoded ? Uri.UnescapeDataString(value.Replace('+', ' ')) : value;
            return key.StartsWith('/') && !folder.StartsWith('/') ? key.TrimStart('/') : key;
        }
        var entries = new List<ListedEntry>();
        string? lastKey = null;
        foreach (var element in root.Elements())
        {
            if (element.Name.LocalName == "Contents" && Child(element, "Key") is { Length: > 0 } raw)
            {
                var key = Decode(raw);
                lastKey = raw;
                var size = long.TryParse(Child(element, "Size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
                // Some providers list folder markers ("images/ab/") as entries. Metashare never writes keys ending in a
                // slash, so they are folders to look into, never objects to read, count, or sweep.
                entries.Add(new ListedEntry(key, size, Child(element, "ETag"), key.EndsWith('/')));
            }
            else if (element.Name.LocalName == "CommonPrefixes" && Child(element, "Prefix") is { Length: > 0 } common)
            {
                entries.Add(new ListedEntry(Decode(common), 0, null, IsFolder: true));
            }
        }
        if (!string.Equals(Child(root, "IsTruncated")?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
        {
            return new ListingPage(entries, null);
        }
        if (Child(root, "NextContinuationToken") is { Length: > 0 } token)
        {
            return new ListingPage(entries, ("continuation-token", token));
        }
        var v1 = root.Elements().Any(e => e.Name.LocalName is "Marker" or "NextMarker");
        var after = Child(root, "NextMarker") is { Length: > 0 } marker ? marker : lastKey;
        if (after is null)
        {
            // Truncated without any way to continue: not a listing this client can follow.
            return null;
        }
        if (urlEncoded)
        {
            after = Uri.UnescapeDataString(after.Replace('+', ' '));
        }
        return new ListingPage(entries, (v1 ? "marker" : "start-after", after));
    }

    /// <summary>
    /// For the reference provider check only: one raw listing request below a prefix, described by its HTTP status and
    /// the XML element names of the response (root, children, and the children of the first entry). It never returns a
    /// key, value, URL, or header.
    /// </summary>
    internal async Task<string> DescribeListingAsync(string prefix, CancellationToken cancellationToken)
    {
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["list-type"] = "2", ["prefix"] = options.Prefix + prefix };
        using var request = new HttpRequestMessage(HttpMethod.Get, BucketUri(SigV4.CanonicalQuery(query)));
        using var response = await SendAsync(request, EmptyPayloadHash, HttpCompletionOption.ResponseContentRead, cancellationToken);
        var status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        try
        {
            var root = XDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)).Root!;
            var children = root.Elements().GroupBy(e => e.Name.LocalName).Select(g => $"{g.Key}x{g.Count()}");
            var first = root.Elements().FirstOrDefault(e => e.Name.LocalName is "Contents" or "CommonPrefixes")?.Elements().Select(e => e.Name.LocalName) ?? [];
            return $"status {status}; root {root.Name.LocalName}; children {string.Join(", ", children)}; first entry {string.Join(", ", first)}";
        }
        catch (XmlException)
        {
            return $"status {status}; not XML";
        }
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

    /// <summary>The virtual-hosted root, also when the configured endpoint already names the bucket in its host.</summary>
    private Uri VirtualHostRoot()
    {
        var host = options.Endpoint.Host.StartsWith(options.Bucket + ".", StringComparison.OrdinalIgnoreCase)
            ? options.Endpoint.Host
            : $"{options.Bucket}.{options.Endpoint.Host}";
        return new UriBuilder(options.Endpoint) { Host = host, Path = "/" }.Uri;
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
