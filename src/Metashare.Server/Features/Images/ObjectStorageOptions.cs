using System.Security.Cryptography;
using System.Text;
using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Images;

/// <summary>
/// The object storage connection from the deployment configuration (decision record 0017). Endpoint, region, bucket,
/// addressing style, and an optional key prefix come from environment variables; the access key and secret key also
/// from files named by <c>METASHARE_S3_ACCESS_KEY_FILE</c> and <c>METASHARE_S3_SECRET_KEY_FILE</c>. The credentials
/// never enter the database, the backup, a response, or a log line. Without any of these variables the share runs
/// without object storage; a partial configuration stops startup with the names of the missing variables.
/// </summary>
public sealed class ObjectStorageOptions
{
    private ObjectStorageOptions(Uri endpoint, string region, string bucket, bool pathStyle, string prefix, string accessKey, string secretKey)
    {
        Endpoint = endpoint;
        Region = region;
        Bucket = bucket;
        PathStyle = pathStyle;
        Prefix = prefix;
        AccessKey = accessKey;
        SecretKey = secretKey;
    }

    public Uri Endpoint { get; }

    public string Region { get; }

    public string Bucket { get; }

    /// <summary>Path-style addressing (<c>https://endpoint/bucket/key</c>), the default, or virtual-hosted style.</summary>
    public bool PathStyle { get; }

    /// <summary>A prefix for every object key, empty or ending in a slash, for a bucket shared with other data.</summary>
    public string Prefix { get; }

    internal string AccessKey { get; }

    internal string SecretKey { get; }

    /// <summary>
    /// A digest of the whole connection, credentials included, that changes whenever any input changes. A successful
    /// verification stores it, so a changed configuration needs a new verification. The digest reveals no credential.
    /// </summary>
    public string Fingerprint
    {
        get
        {
            var text = string.Join('\n', "metashare-object-storage-v1", Endpoint.AbsoluteUri, Region, Bucket, PathStyle ? "path" : "virtual", Prefix,
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(AccessKey))),
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(SecretKey))));
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        }
    }

    /// <summary>The configuration keys without the <c>METASHARE_</c> prefix.</summary>
    public static readonly IReadOnlyList<string> Keys = ["S3_ENDPOINT", "S3_REGION", "S3_BUCKET", "S3_ACCESS_KEY", "S3_SECRET_KEY"];

    /// <summary>Reads the connection, or returns null when object storage is not configured at all.</summary>
    public static ObjectStorageOptions? Load(IConfiguration configuration)
    {
        var endpointText = configuration["S3_ENDPOINT"]?.Trim();
        var region = configuration["S3_REGION"]?.Trim();
        var bucket = configuration["S3_BUCKET"]?.Trim();
        var accessKey = MetashareOptions.ReadSecret(configuration, "S3_ACCESS_KEY")?.Trim();
        var secretKey = MetashareOptions.ReadSecret(configuration, "S3_SECRET_KEY")?.Trim();
        var values = new[] { endpointText, region, bucket, accessKey, secretKey };
        if (values.All(string.IsNullOrEmpty))
        {
            return null;
        }
        var missing = Keys.Where((_, i) => string.IsNullOrEmpty(values[i])).Select(k => MetashareOptions.EnvironmentPrefix + k).ToList();
        if (missing.Count > 0)
        {
            // Names only, never values.
            throw new InvalidOperationException(
                $"The object storage configuration is incomplete. Set {string.Join(", ", missing)} as well, or remove all object storage settings.");
        }
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || endpoint.AbsolutePath.Trim('/').Length > 0)
        {
            throw new InvalidOperationException(
                $"{MetashareOptions.EnvironmentPrefix}S3_ENDPOINT must be the HTTPS address of the storage service without a path, for example https://s3.example.com.");
        }
        if (!IsValidBucket(bucket!))
        {
            throw new InvalidOperationException(
                $"{MetashareOptions.EnvironmentPrefix}S3_BUCKET must be a bucket name of 3 to 63 lowercase letters, digits, dots, and hyphens.");
        }
        if (region!.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
        {
            throw new InvalidOperationException($"{MetashareOptions.EnvironmentPrefix}S3_REGION must contain only letters, digits, hyphens, and underscores.");
        }
        var pathStyle = configuration["S3_PATH_STYLE"]?.Trim() switch
        {
            null or "" or "true" or "TRUE" or "True" or "1" => true,
            "false" or "FALSE" or "False" or "0" => false,
            _ => throw new InvalidOperationException($"{MetashareOptions.EnvironmentPrefix}S3_PATH_STYLE must be true or false."),
        };
        var prefix = (configuration["S3_PREFIX"] ?? "").Trim().Trim('/');
        if (prefix.Length > 200 || prefix.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/')))
        {
            throw new InvalidOperationException(
                $"{MetashareOptions.EnvironmentPrefix}S3_PREFIX may contain only letters, digits, hyphens, underscores, dots, and slashes.");
        }
        return new ObjectStorageOptions(new Uri(endpoint.GetLeftPart(UriPartial.Authority) + "/"), region!, bucket!, pathStyle,
            prefix.Length == 0 ? "" : prefix + "/", accessKey!, secretKey!);
    }

    private static bool IsValidBucket(string bucket) =>
        bucket.Length is >= 3 and <= 63
        && bucket.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.')
        && char.IsAsciiLetterOrDigit(bucket[0]) && char.IsAsciiLetterOrDigit(bucket[^1]);
}

/// <summary>The optional object storage connection, registered once. <see cref="Options"/> is null without one.</summary>
public sealed record ObjectStorageConfiguration(ObjectStorageOptions? Options)
{
    public bool IsConfigured => Options is not null;
}
