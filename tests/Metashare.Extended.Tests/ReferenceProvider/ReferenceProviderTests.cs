using System.Text;
using Metashare.Server.Features.Images;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Metashare.Extended.Tests.ReferenceProvider;

/// <summary>
/// The optional reference provider check (Vision: releases and updates): the basic operations Metashare uses — put,
/// head, get, replace, list with a prefix, delete — against the Bunny Storage test zone. It runs only in the opt-in
/// <c>reference-provider</c> suite, which reads the zone's connection from a local credentials file; the integration
/// suite excludes it. It writes only below one unique prefix and deletes exactly the objects it created. Failures name
/// the step and an error code only, never the endpoint, bucket, keys, or response bodies.
/// </summary>
[Trait("Suite", "reference-provider")]
public sealed class ReferenceProviderTests
{
    private static readonly string[] Variables =
    [
        "METASHARE_TEST_S3_ENDPOINT", "METASHARE_TEST_S3_REGION", "METASHARE_TEST_S3_BUCKET",
        "METASHARE_TEST_S3_ACCESS_KEY", "METASHARE_TEST_S3_SECRET_KEY",
    ];

    [Fact]
    public async Task The_reference_provider_supports_the_basic_operations()
    {
        var missing = Variables.Where(v => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v))).ToList();
        Assert.True(missing.Count == 0, $"Run this check through scripts/extended-tests.sh reference-provider. Missing: {string.Join(", ", missing)}");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["S3_ENDPOINT"] = Environment.GetEnvironmentVariable("METASHARE_TEST_S3_ENDPOINT"),
            ["S3_REGION"] = Environment.GetEnvironmentVariable("METASHARE_TEST_S3_REGION"),
            ["S3_BUCKET"] = Environment.GetEnvironmentVariable("METASHARE_TEST_S3_BUCKET"),
            ["S3_ACCESS_KEY"] = Environment.GetEnvironmentVariable("METASHARE_TEST_S3_ACCESS_KEY"),
            ["S3_SECRET_KEY"] = Environment.GetEnvironmentVariable("METASHARE_TEST_S3_SECRET_KEY"),
            ["S3_PATH_STYLE"] = Environment.GetEnvironmentVariable("METASHARE_TEST_S3_PATH_STYLE") ?? "true",
        }).Build();
        ObjectStorageOptions options;
        try
        {
            options = ObjectStorageOptions.Load(configuration)!;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or UriFormatException)
        {
            Assert.Fail("The reference provider settings are invalid.");
            return;
        }

        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
        var storage = new S3ObjectStorage(options, http, new ObjectStorageHealth(new FakeTimeProvider(DateTimeOffset.UtcNow)));
        var prefix = $"metashare-reference-check/{Guid.NewGuid():N}/";
        var created = new List<string>();
        var step = "put";
        try
        {
            var first = Encoding.UTF8.GetBytes("Metashare reference provider check, first object.");
            var second = Encoding.UTF8.GetBytes("Metashare reference provider check, second object.");
            foreach (var (name, content) in new[] { ("a.txt", first), ("nested/b.txt", second) })
            {
                created.Add(prefix + name);
                await storage.PutAsync(prefix + name, content, "text/plain", CancellationToken.None);
            }

            step = "head";
            var info = await storage.HeadAsync(prefix + "a.txt", CancellationToken.None);
            Assert.True(info is not null && info.Size == first.Length, "head: the object or its size is wrong.");

            step = "get";
            await using (var stored = await storage.GetAsync(prefix + "a.txt", CancellationToken.None))
            {
                Assert.True(stored is not null, "get: the object is missing.");
                using var buffer = new MemoryStream();
                await stored.Content.CopyToAsync(buffer);
                Assert.True(buffer.ToArray().AsSpan().SequenceEqual(first), "get: the content differs.");
            }

            step = "replace";
            var replacement = Encoding.UTF8.GetBytes("Metashare reference provider check, first object, replaced.");
            await storage.PutAsync(prefix + "a.txt", replacement, "text/plain", CancellationToken.None);
            await using (var stored = await storage.GetAsync(prefix + "a.txt", CancellationToken.None))
            {
                Assert.True(stored is not null, "replace: the object is missing.");
                using var buffer = new MemoryStream();
                await stored.Content.CopyToAsync(buffer);
                Assert.True(buffer.ToArray().AsSpan().SequenceEqual(replacement), "replace: the content was not replaced.");
            }

            step = "list";
            var listed = new List<string>();
            await foreach (var item in storage.ListAsync(prefix, CancellationToken.None))
            {
                listed.Add(item.Key);
            }
            // Counts and XML element names only: the listing may hold keys the check did not create, and no key,
            // value, or address is ever printed.
            if (!listed.Order().SequenceEqual(created.Order()))
            {
                Assert.Fail($"list: {listed.Count} keys listed, {created.Count} created, {created.Count(c => !listed.Contains(c))} created keys missing; "
                    + await storage.DescribeListingAsync(prefix, CancellationToken.None));
            }

            step = "anonymous_read";
            var anonymous = await storage.AnonymousReadStatusAsync(prefix + "a.txt", CancellationToken.None);
            Assert.True(anonymous is >= 400 and < 500, "anonymous_read: the zone serves objects without a signature.");

            step = "delete";
            foreach (var key in created.ToList())
            {
                await storage.DeleteAsync(key, CancellationToken.None);
                created.Remove(key);
            }
            Assert.True(await storage.HeadAsync(prefix + "a.txt", CancellationToken.None) is null, "delete: the object is still there.");
        }
        catch (ObjectStorageException ex)
        {
            Assert.Fail($"{step}: the provider call failed ({ex.Code}{(ex.Status is { } status ? $", status {status}" : "")}).");
        }
        catch (HttpRequestException)
        {
            Assert.Fail($"{step}: the provider could not be reached.");
        }
        finally
        {
            foreach (var key in created)
            {
                try
                {
                    await storage.DeleteAsync(key, CancellationToken.None);
                }
                catch (Exception ex) when (ex is ObjectStorageException or HttpRequestException)
                {
                    // Best effort: the check already failed and reports the original step.
                }
            }
        }
    }
}
