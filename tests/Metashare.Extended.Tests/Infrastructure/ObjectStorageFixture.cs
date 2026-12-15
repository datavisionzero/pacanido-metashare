using System.Net;
using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Metashare.Server.Features.Images;

[assembly: AssemblyFixture(typeof(Metashare.Extended.Tests.Infrastructure.ObjectStorageFixture))]

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// One private bucket in the shared S3-compatible storage container, with the configuration a share needs. The keys
/// are throwaway values of the test container, never real credentials.
/// </summary>
public sealed record TestBucket(Uri Endpoint, string Region, string Name, string AccessKey, string SecretKey)
{
    /// <summary>The server configuration for this bucket, keys without the <c>METASHARE_</c> prefix.</summary>
    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["S3_ENDPOINT"] = Endpoint.ToString(),
        ["S3_REGION"] = Region,
        ["S3_BUCKET"] = Name,
        ["S3_ACCESS_KEY"] = AccessKey,
        ["S3_SECRET_KEY"] = SecretKey,
        ["S3_PATH_STYLE"] = "true",
    };

    /// <summary>The URL of an object for an unsigned request, to prove that the bucket refuses anonymous reads.</summary>
    public Uri ObjectUrl(string key) => new(Endpoint, $"{Name}/{key}");
}

/// <summary>
/// One S3-compatible storage container (RustFS) for the whole test run, started on first use so suites without images
/// never start it. Each test creates its own bucket, so tests stay isolated and can run in parallel. Buckets are
/// private: only signed requests succeed.
/// </summary>
public sealed class ObjectStorageFixture : IAsyncLifetime
{
    public const string Image = "rustfs/rustfs:1.0.4";
    public const string Region = "us-east-1";
    private const int Port = 9000;

    /// <summary>Set to bind the storage container to a fixed host port instead of a random one.</summary>
    public const string HostPortVariable = "METASHARE_TEST_S3_PORT";

    // Throwaway keys of the disposable container.
    private readonly string _accessKey = "test" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
    private readonly string _secretKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
    private readonly IContainer _container;
    private readonly SemaphoreSlim _start = new(1, 1);
    private bool _started;
    private int _counter;

    public ObjectStorageFixture()
    {
        var builder = new ContainerBuilder(Image)
            .WithEnvironment("RUSTFS_ACCESS_KEY", _accessKey)
            .WithEnvironment("RUSTFS_SECRET_KEY", _secretKey)
            .WithCommand("/data")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(Port).ForPath("/health")));
        builder = int.TryParse(Environment.GetEnvironmentVariable(HostPortVariable), System.Globalization.CultureInfo.InvariantCulture, out var hostPort)
            ? builder.WithPortBinding(hostPort, Port)
            : builder.WithPortBinding(Port, assignRandomHostPort: true);
        _container = builder.Build();
    }

    public Uri Endpoint => new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(Port)}/");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        _start.Dispose();
    }

    /// <summary>Creates a new empty private bucket with a unique name.</summary>
    public async Task<TestBucket> CreateBucketAsync()
    {
        await _start.WaitAsync();
        try
        {
            if (!_started)
            {
                await _container.StartAsync();
                _started = true;
            }
        }
        finally
        {
            _start.Release();
        }
        var name = $"share-{Interlocked.Increment(ref _counter)}-{Guid.NewGuid():N}"[..40].TrimEnd('-');
        using var http = new HttpClient();
        // The health endpoint answers before the storage layer is ready, which then reports 503 for a moment.
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(Endpoint, name));
            SigV4.Sign(request, Region, _accessKey, _secretKey, Convert.ToHexStringLower(SHA256.HashData([])), DateTimeOffset.UtcNow);
            using var response = await http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return new TestBucket(Endpoint, Region, name, _accessKey, _secretKey);
            }
            if (response.StatusCode != HttpStatusCode.ServiceUnavailable || attempt == 60)
            {
                throw new InvalidOperationException($"Creating the test bucket failed with {(int)response.StatusCode}.");
            }
            await Task.Delay(500);
        }
    }

    /// <summary>
    /// Makes a bucket readable without credentials through a bucket policy, or private again by deleting the policy,
    /// the way an operator might misconfigure a provider. Uses the basic S3 policy operation of the container.
    /// </summary>
    public async Task SetPublicReadAsync(TestBucket bucket, bool publicRead)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(publicRead ? HttpMethod.Put : HttpMethod.Delete, new Uri(Endpoint, $"{bucket.Name}?policy="));
        var body = publicRead
            ? System.Text.Encoding.UTF8.GetBytes($$"""
                {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":["*"]},"Action":["s3:GetObject"],"Resource":["arn:aws:s3:::{{bucket.Name}}/*"]}]}
                """)
            : [];
        if (publicRead)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }
        SigV4.Sign(request, Region, _accessKey, _secretKey, Convert.ToHexStringLower(SHA256.HashData(body)), DateTimeOffset.UtcNow);
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Changing the bucket policy failed with {(int)response.StatusCode}.");
        }
    }
}
