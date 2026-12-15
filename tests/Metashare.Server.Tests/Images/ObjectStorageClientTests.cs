using Metashare.Server.Features.Images;
using Microsoft.Extensions.Configuration;

namespace Metashare.Server.Tests.Images;

public sealed class ObjectStorageClientTests
{
    private const string AccessKey = "AKIAIOSFODNN7EXAMPLE";
    private const string SecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
    private const string EmptyHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
    private static readonly DateTimeOffset ExampleTime = new(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);

    // The signature examples of the AWS documentation "Signature Calculations for the Authorization Header".
    [Theory]
    [InlineData("https://examplebucket.s3.amazonaws.com/?lifecycle=", "fea454ca298b7da1c68078a5d1bdbfbbe0d65c699e0f91ac7a200a0136783543")]
    [InlineData("https://examplebucket.s3.amazonaws.com/?max-keys=2&prefix=J", "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7")]
    public void Signatures_match_the_published_aws_examples(string url, string signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        SigV4.Sign(request, "us-east-1", AccessKey, SecretKey, EmptyHash, ExampleTime);

        Assert.Equal(
            $"AWS4-HMAC-SHA256 Credential={AccessKey}/20130524/us-east-1/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature={signature}",
            request.Headers.GetValues("Authorization").Single());
        Assert.Equal("20130524T000000Z", request.Headers.GetValues("x-amz-date").Single());
    }

    [Fact]
    public void Keys_and_queries_use_the_s3_encoding()
    {
        Assert.Equal("images/ab/a%20b%2Bc~.webp", SigV4.EncodePath("images/ab/a b+c~.webp"));
        Assert.Equal("continuation-token=a%2Fb%3D&list-type=2&prefix=images%2F",
            SigV4.CanonicalQuery(new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["prefix"] = "images/",
                ["list-type"] = "2",
                ["continuation-token"] = "a/b=",
            }));
    }

    [Fact]
    public void Without_any_setting_storage_is_not_configured()
    {
        Assert.Null(ObjectStorageOptions.Load(Configuration([])));
    }

    [Fact]
    public void A_partial_configuration_names_the_missing_settings_but_no_value()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ObjectStorageOptions.Load(Configuration(new()
        {
            ["S3_ENDPOINT"] = "https://storage.example.test",
            ["S3_ACCESS_KEY"] = "access-key-value-123",
        })));

        Assert.Contains("METASHARE_S3_REGION", error.Message, StringComparison.Ordinal);
        Assert.Contains("METASHARE_S3_BUCKET", error.Message, StringComparison.Ordinal);
        Assert.Contains("METASHARE_S3_SECRET_KEY", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("access-key-value-123", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_fingerprint_follows_every_setting_without_revealing_the_keys()
    {
        var settings = new Dictionary<string, string?>
        {
            ["S3_ENDPOINT"] = "https://storage.example.test/",
            ["S3_REGION"] = "de",
            ["S3_BUCKET"] = "metashare-images",
            ["S3_ACCESS_KEY"] = "access-key-value-123",
            ["S3_SECRET_KEY"] = "secret-key-value-456",
        };
        var options = ObjectStorageOptions.Load(Configuration(settings))!;
        Assert.True(options.PathStyle);
        Assert.Equal("", options.Prefix);
        Assert.Matches("^[0-9a-f]{64}$", options.Fingerprint);
        Assert.DoesNotContain("access-key-value-123", options.ToString(), StringComparison.Ordinal);

        var rotated = ObjectStorageOptions.Load(Configuration(new(settings) { ["S3_SECRET_KEY"] = "secret-key-value-789" }))!;
        var otherBucket = ObjectStorageOptions.Load(Configuration(new(settings) { ["S3_BUCKET"] = "other-bucket" }))!;
        Assert.NotEqual(options.Fingerprint, rotated.Fingerprint);
        Assert.NotEqual(options.Fingerprint, otherBucket.Fingerprint);
        Assert.Equal(options.Fingerprint, ObjectStorageOptions.Load(Configuration(settings))!.Fingerprint);
    }

    [Theory]
    [InlineData("S3_ENDPOINT", "ftp://storage.example.test")]
    [InlineData("S3_ENDPOINT", "https://user:pass@storage.example.test")]
    [InlineData("S3_ENDPOINT", "https://storage.example.test/bucket")]
    [InlineData("S3_BUCKET", "Bad_Bucket")]
    [InlineData("S3_REGION", "de central")]
    [InlineData("S3_PATH_STYLE", "maybe")]
    [InlineData("S3_PREFIX", "../escape?")]
    public void Invalid_settings_stop_startup(string key, string value)
    {
        var settings = new Dictionary<string, string?>
        {
            ["S3_ENDPOINT"] = "https://storage.example.test",
            ["S3_REGION"] = "de",
            ["S3_BUCKET"] = "metashare-images",
            ["S3_ACCESS_KEY"] = "access",
            ["S3_SECRET_KEY"] = "secret",
            [key] = value,
        };
        var error = Assert.Throws<InvalidOperationException>(() => ObjectStorageOptions.Load(Configuration(settings)));
        Assert.DoesNotContain("secret", error.Message.Replace("SECRET", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listings_skip_folder_markers_and_follow_continuation_tokens()
    {
        var pages = new Queue<string>([
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">
              <IsTruncated>true</IsTruncated><NextContinuationToken>page-2</NextContinuationToken>
              <Contents><Key>check/</Key><Size>0</Size></Contents>
              <Contents><Key>check/a.txt</Key><Size>5</Size><ETag>"a"</ETag></Contents>
              <Contents><Key>check/nested/</Key><Size>0</Size></Contents>
            </ListBucketResult>
            """,
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">
              <IsTruncated>false</IsTruncated>
              <Contents><Key>check/nested/b.txt</Key><Size>7</Size></Contents>
            </ListBucketResult>
            """,
        ]);
        var queries = new List<string>();
        using var http = new HttpClient(new StubHandler(request =>
        {
            queries.Add(request.RequestUri!.Query);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(pages.Dequeue()) };
        }));
        var options = ObjectStorageOptions.Load(Configuration(new()
        {
            ["S3_ENDPOINT"] = "https://storage.example.test",
            ["S3_REGION"] = "de",
            ["S3_BUCKET"] = "metashare-images",
            ["S3_ACCESS_KEY"] = "access",
            ["S3_SECRET_KEY"] = "secret",
        }))!;
        var storage = new S3ObjectStorage(options, http, new ObjectStorageHealth(TimeProvider.System));

        var listed = new List<StoredObjectInfo>();
        await foreach (var item in storage.ListAsync("check/", CancellationToken.None))
        {
            listed.Add(item);
        }

        Assert.Equal(["check/a.txt", "check/nested/b.txt"], listed.Select(i => i.Key));
        Assert.Equal([5L, 7L], listed.Select(i => i.Size));
        Assert.Equal(2, queries.Count);
        Assert.Contains("continuation-token=page-2", queries[1], StringComparison.Ordinal);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
