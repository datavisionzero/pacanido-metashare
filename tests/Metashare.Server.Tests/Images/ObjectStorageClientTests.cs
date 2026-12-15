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

    /// <summary>A provider that lists one folder level only: folders come back as markers or common prefixes.</summary>
    [Fact]
    public async Task Listings_descend_into_folders_of_providers_that_list_one_level()
    {
        var (storage, requests) = Storage(request => Query(request)["prefix"] switch
        {
            "check/" => """
                <ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">
                  <Name>metashare-images</Name><Prefix>check/</Prefix><IsTruncated>false</IsTruncated>
                  <Contents><Key>check/</Key><Size>0</Size></Contents>
                  <Contents><Key>check/a.txt</Key><Size>5</Size></Contents>
                  <Contents><Key>check/nested/</Key><Size>0</Size></Contents>
                  <CommonPrefixes><Prefix>check/other/</Prefix></CommonPrefixes>
                </ListBucketResult>
                """,
            "check/nested/" => """<ListBucketResult><Contents><Key>check/nested/</Key></Contents><Contents><Key>check/nested/b.txt</Key><Size>7</Size></Contents></ListBucketResult>""",
            "check/other/" => """<ListBucketResult><Contents><Key>check/other/deep/c.txt</Key><Size>9</Size></Contents></ListBucketResult>""",
            var other => throw new InvalidOperationException($"Unexpected prefix {other}."),
        });

        var listed = await ListAsync(storage, "check/");

        Assert.Equal(["check/a.txt", "check/nested/b.txt", "check/other/deep/c.txt"], listed.Select(i => i.Key));
        Assert.Equal([5L, 7L, 9L], listed.Select(i => i.Size));
        Assert.Equal(["check/", "check/nested/", "check/other/"], requests.Select(r => Query(r)["prefix"]));
    }

    /// <summary>A recursive listing that also returns folder markers needs no second request.</summary>
    [Fact]
    public async Task Listings_do_not_list_a_folder_again_when_its_keys_were_already_listed()
    {
        var (storage, requests) = Storage(_ => """
            <ListBucketResult><Contents><Key>images/ab/</Key></Contents><Contents><Key>images/ab/x.webp</Key><Size>3</Size></Contents></ListBucketResult>
            """);

        Assert.Equal(["images/ab/x.webp"], (await ListAsync(storage, "images/")).Select(i => i.Key));
        Assert.Single(requests);
    }

    [Fact]
    public async Task Listings_accept_responses_without_namespace_counts_sizes_or_truncation_flag()
    {
        var (storage, _) = Storage(_ => """
            <?xml version="1.0" encoding="UTF-8"?>
            <ListBucketResult><Contents><Key>check/a.txt</Key></Contents><Contents><Key>check/b.txt</Key><Size>12</Size></Contents></ListBucketResult>
            """);

        var listed = await ListAsync(storage, "check/");

        Assert.Equal([("check/a.txt", 0L, (string?)null), ("check/b.txt", 12L, null)], listed.Select(i => (i.Key, i.Size, i.ETag)));
    }

    [Fact]
    public async Task Version_1_responses_continue_with_the_next_marker_or_the_last_key()
    {
        var pages = new Queue<string>([
            """<ListBucketResult><Marker></Marker><NextMarker>check/b.txt</NextMarker><IsTruncated>true</IsTruncated><Contents><Key>check/a.txt</Key></Contents><Contents><Key>check/b.txt</Key></Contents></ListBucketResult>""",
            """<ListBucketResult><Marker>check/b.txt</Marker><IsTruncated>true</IsTruncated><Contents><Key>check/c.txt</Key></Contents></ListBucketResult>""",
            """<ListBucketResult><Marker>check/c.txt</Marker><IsTruncated>false</IsTruncated><Contents><Key>check/d.txt</Key></Contents></ListBucketResult>""",
        ]);
        var (storage, requests) = Storage(_ => pages.Dequeue());

        Assert.Equal(["check/a.txt", "check/b.txt", "check/c.txt", "check/d.txt"], (await ListAsync(storage, "check/")).Select(i => i.Key));
        Assert.False(Query(requests[0]).ContainsKey("marker"));
        Assert.Equal("check/b.txt", Query(requests[1])["marker"]);
        Assert.Equal("check/c.txt", Query(requests[2])["marker"]);
    }

    [Fact]
    public async Task Version_2_responses_without_a_token_continue_after_the_last_key()
    {
        var pages = new Queue<string>([
            """<ListBucketResult><IsTruncated>True</IsTruncated><KeyCount>1</KeyCount><Contents><Key>check/a.txt</Key></Contents></ListBucketResult>""",
            """<ListBucketResult><IsTruncated>false</IsTruncated><Contents><Key>check/b.txt</Key></Contents></ListBucketResult>""",
        ]);
        var (storage, requests) = Storage(_ => pages.Dequeue());

        Assert.Equal(["check/a.txt", "check/b.txt"], (await ListAsync(storage, "check/")).Select(i => i.Key));
        Assert.Equal("check/a.txt", Query(requests[1])["start-after"]);
    }

    [Fact]
    public async Task Listings_decode_url_encoded_keys_and_drop_leading_slashes()
    {
        var (storage, _) = Storage(_ => """
            <ListBucketResult xmlns="http://example.test/other-namespace">
              <EncodingType>url</EncodingType>
              <Contents><Key>check%2Fa%20b%2Bc.txt</Key></Contents>
              <Contents><Key>/check/d.txt</Key></Contents>
            </ListBucketResult>
            """);

        Assert.Equal(["check/a b+c.txt", "check/d.txt"], (await ListAsync(storage, "check/")).Select(i => i.Key));
    }

    /// <summary>A provider that ignores the prefix must never widen a sweep beyond it.</summary>
    [Fact]
    public async Task Listings_never_return_keys_outside_the_prefix()
    {
        var (storage, _) = Storage(_ => """
            <ListBucketResult><Contents><Key>backups/x.zip</Key></Contents><Contents><Key>images/ab/y.webp</Key></Contents><Contents><Key>imagesX/z.webp</Key></Contents></ListBucketResult>
            """, new() { ["S3_PREFIX"] = "" });

        Assert.Equal(["images/ab/y.webp"], (await ListAsync(storage, "images/")).Select(i => i.Key));
    }

    [Fact]
    public async Task Listings_with_a_configured_prefix_return_keys_relative_to_it()
    {
        var (storage, requests) = Storage(_ => """
            <ListBucketResult><Contents><Key>share-a/images/ab/y.webp</Key></Contents><Contents><Key>share-b/images/ab/z.webp</Key></Contents></ListBucketResult>
            """, new() { ["S3_PREFIX"] = "share-a/" });

        Assert.Equal(["images/ab/y.webp"], (await ListAsync(storage, "images/")).Select(i => i.Key));
        Assert.Equal("share-a/images/", Query(requests[0])["prefix"]);
    }

    [Theory]
    [InlineData("""<Error><Code>AccessDenied</Code></Error>""")]
    [InlineData("""not xml""")]
    [InlineData("""<ListBucketResult><IsTruncated>true</IsTruncated></ListBucketResult>""")]
    public async Task Responses_that_are_not_followable_listings_fail_with_a_code(string body)
    {
        var (storage, _) = Storage(_ => body);

        var error = await Assert.ThrowsAsync<ObjectStorageException>(() => ListAsync(storage, "check/"));
        Assert.Equal("invalid_response", error.Code);
    }

    [Fact]
    public async Task A_provider_that_repeats_a_page_does_not_loop()
    {
        var (storage, requests) = Storage(_ => """
            <ListBucketResult><IsTruncated>true</IsTruncated><NextContinuationToken>same</NextContinuationToken><Contents><Key>check/a.txt</Key></Contents></ListBucketResult>
            """);

        Assert.Equal("invalid_response", (await Assert.ThrowsAsync<ObjectStorageException>(() => ListAsync(storage, "check/"))).Code);
        Assert.Equal(2, requests.Count);
    }

    [Theory]
    [InlineData("https://storage.example.test", "true", "storage.example.test", "/metashare-images")]
    [InlineData("https://storage.example.test:9443/", "true", "storage.example.test", "/metashare-images")]
    [InlineData("https://storage.example.test", "false", "metashare-images.storage.example.test", "/")]
    [InlineData("https://metashare-images.storage.example.test", "false", "metashare-images.storage.example.test", "/")]
    public async Task Bucket_addresses_follow_the_addressing_style_without_doubling_the_bucket(string endpoint, string pathStyle, string host, string path)
    {
        var (storage, requests) = Storage(_ => "<ListBucketResult/>", new() { ["S3_ENDPOINT"] = endpoint, ["S3_PATH_STYLE"] = pathStyle });

        await ListAsync(storage, "images/");

        Assert.Equal((host, path), (requests[0].RequestUri!.Host, requests[0].RequestUri!.AbsolutePath));
        Assert.Equal("list-type=2&prefix=images%2F", requests[0].RequestUri!.Query.TrimStart('?'));
    }

    private static (S3ObjectStorage Storage, List<HttpRequestMessage> Requests) Storage(Func<HttpRequestMessage, string> respond, Dictionary<string, string?>? overrides = null)
    {
        var requests = new List<HttpRequestMessage>();
        var http = new HttpClient(new StubHandler(request =>
        {
            requests.Add(request);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(respond(request)) };
        }));
        var settings = new Dictionary<string, string?>
        {
            ["S3_ENDPOINT"] = "https://storage.example.test",
            ["S3_REGION"] = "de",
            ["S3_BUCKET"] = "metashare-images",
            ["S3_ACCESS_KEY"] = "access",
            ["S3_SECRET_KEY"] = "secret",
        };
        foreach (var (key, value) in overrides ?? [])
        {
            settings[key] = value;
        }
        return (new S3ObjectStorage(ObjectStorageOptions.Load(Configuration(settings))!, http, new ObjectStorageHealth(TimeProvider.System)), requests);
    }

    private static async Task<List<StoredObjectInfo>> ListAsync(S3ObjectStorage storage, string prefix)
    {
        var listed = new List<StoredObjectInfo>();
        await foreach (var item in storage.ListAsync(prefix, CancellationToken.None))
        {
            listed.Add(item);
        }
        return listed;
    }

    private static Dictionary<string, string> Query(HttpRequestMessage request) =>
        request.RequestUri!.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : ""), StringComparer.Ordinal);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
