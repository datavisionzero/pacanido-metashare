using System.Security.Cryptography;
using Metashare.Core.Errors;
using Metashare.Server.Features.SourceApi;

namespace Metashare.Server.Tests;

/// <summary>M1-08: an unexpected exception inside a lookup never carries a submitted hash into a log or an error trace.</summary>
public sealed class LookupBoundaryTests
{
    private static string NewHash() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    [Fact]
    public async Task An_exception_whose_message_names_a_submitted_hash_is_rethrown_without_any_message()
    {
        var hash = NewHash();
        var thrown = await Assert.ThrowsAsync<LookupFailedException>(() => LookupBoundary.RunAsync<int>(() => FailWithKeyAsync(hash)));

        // Everything a logger writes for the exception: type, message, inner chain, and stack trace.
        var trace = thrown.ToString();
        Assert.False(trace.Contains(hash, StringComparison.OrdinalIgnoreCase), "The submitted hash survived in the exception text.");
        Assert.False(thrown.Message.Contains(hash, StringComparison.OrdinalIgnoreCase), "The submitted hash survived in the message.");
        Assert.Null(thrown.InnerException);

        // The diagnosis survives: the type chain, the frame where the failure originated, and the boundary.
        Assert.Contains("System.InvalidOperationException <- System.Collections.Generic.KeyNotFoundException", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(FailWithKeyAsync), trace, StringComparison.Ordinal);
        Assert.Contains(nameof(Indexer), trace, StringComparison.Ordinal);
        Assert.Contains("rethrown at the lookup boundary", trace, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Expected_outcomes_and_cancellation_pass_unchanged()
    {
        var notFound = MetashareException.NotFound("no_match", "No published file version matches this file.");
        Assert.Same(notFound, await Assert.ThrowsAsync<MetashareException>(() => LookupBoundary.RunAsync<int>(() => throw notFound)));
        await Assert.ThrowsAsync<OperationCanceledException>(() => LookupBoundary.RunAsync<int>(() => throw new OperationCanceledException()));
        Assert.Equal(7, await LookupBoundary.RunAsync(() => Task.FromResult(7)));
    }

    private static async Task<int> FailWithKeyAsync(string hash)
    {
        await Task.Yield();
        try
        {
            return Indexer(hash);
        }
        catch (KeyNotFoundException ex)
        {
            throw new InvalidOperationException($"Could not answer the lookup for {hash}.", ex);
        }
    }

    // A dictionary indexer keyed by a submitted value puts the key into the exception message.
    private static int Indexer(string hash) => new Dictionary<string, int>()[hash];
}
