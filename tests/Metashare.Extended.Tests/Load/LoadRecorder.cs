using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Load;

/// <summary>One finished request of the load scenario: the operation, its status and error code, and its duration.</summary>
public sealed record LoadSample(string Operation, int Status, string? Code, double Milliseconds);

/// <summary>
/// Records every request of the load scenario with its latency and outcome, and the number of requests in flight. It
/// keeps operation names, statuses, error codes, and durations only: never a hash, a key, a URL, or a body.
/// </summary>
public sealed class LoadRecorder
{
    /// <summary>Refusals the share gives on purpose: rapid-action throttling, the daily allowance, and lost races.</summary>
    public static readonly HashSet<string> DeliberateCodes = new(StringComparer.Ordinal)
    {
        "too_many_actions", "lookup_throttled", "daily_limit_reached",
        // Competing review decisions and locks: exactly one of two racing members wins, the other is told why.
        "stale_decision", "stale_revision", "submission_not_open", "records_locked", "preview_outdated", "hash_conflict",
        "draft_exists", "draft_conflict", "consequence_changed", "manual_decision_required",
        // The limit on unpublished work: a contributor with 20 open submissions waits for decisions.
        "limit_reached",
    };

    private readonly ConcurrentQueue<LoadSample> _samples = new();
    private readonly ConcurrentQueue<int> _inFlightSamples = new();
    private int _inFlight;
    private int _maxInFlight;

    public IReadOnlyCollection<LoadSample> Samples => _samples;

    public int MaxInFlight => _maxInFlight;

    public IReadOnlyCollection<int> InFlightSamples => _inFlightSamples;

    /// <summary>Sends a request, records it, and returns the response with its body read.</summary>
    public async Task<(HttpStatusCode Status, string Body)> SendAsync(string operation, Func<Task<HttpResponseMessage>> send)
    {
        var inFlight = Interlocked.Increment(ref _inFlight);
        int seen;
        while (inFlight > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, inFlight, seen) != seen)
        {
        }
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await send();
            var body = await response.Content.ReadAsStringAsync();
            watch.Stop();
            _samples.Enqueue(new LoadSample(operation, (int)response.StatusCode, response.IsSuccessStatusCode ? null : CodeOf(body), watch.Elapsed.TotalMilliseconds));
            return (response.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            _samples.Enqueue(new LoadSample(operation, 0, ex.GetType().Name, watch.Elapsed.TotalMilliseconds));
            return (0, "");
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    /// <summary>Samples the requests in flight until the token ends, for the mean actual concurrency.</summary>
    public async Task SampleConcurrencyAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                _inFlightSamples.Enqueue(Volatile.Read(ref _inFlight));
                await Task.Delay(50, stop);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Responses that are neither a success nor a deliberate refusal.</summary>
    public IEnumerable<LoadSample> Unexpected =>
        _samples.Where(s => s.Status is < 200 or >= 300 && !(s.Status is 409 or 429 && s.Code is not null && DeliberateCodes.Contains(s.Code)));

    public static string? CodeOf(string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject json || json["code"] is not JsonValue code)
            {
                return null;
            }
            // A validation failure names its first field and reason, so the report shows what was refused.
            return json["fields"] is JsonArray { Count: > 0 } fields && fields[0] is JsonObject first
                ? $"{code.GetValue<string>()} ({first["field"]?.GetValue<string>()}: {first["code"]?.GetValue<string>()})"
                : code.GetValue<string>();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0)
        {
            return double.NaN;
        }
        var rank = p / 100 * (sorted.Count - 1);
        var low = (int)Math.Floor(rank);
        var high = (int)Math.Ceiling(rank);
        return sorted[low] + (sorted[high] - sorted[low]) * (rank - low);
    }

    /// <summary>A Markdown table of latency per operation and of the outcomes by status and code.</summary>
    public string LatencyTable(TimeSpan duration)
    {
        var lines = new List<string>
        {
            "| Operation | Requests | Per second | Median ms | p95 ms | p99 ms | Max ms |",
            "| --- | ---: | ---: | ---: | ---: | ---: | ---: |",
        };
        foreach (var group in _samples.Where(s => s.Status is >= 200 and < 300).GroupBy(s => s.Operation).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var sorted = group.Select(s => s.Milliseconds).Order().ToList();
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"| {group.Key} | {sorted.Count} | {sorted.Count / duration.TotalSeconds:F1} | {Percentile(sorted, 50):F1} | {Percentile(sorted, 95):F1} | {Percentile(sorted, 99):F1} | {sorted[^1]:F1} |"));
        }
        return string.Join('\n', lines);
    }

    public string OutcomeTable()
    {
        var total = _samples.Count;
        var lines = new List<string>
        {
            "| Status | Code | Requests | Share of all | Deliberate |",
            "| ---: | --- | ---: | ---: | --- |",
        };
        foreach (var group in _samples.GroupBy(s => (s.Status, s.Code)).OrderBy(g => g.Key.Status).ThenBy(g => g.Key.Code, StringComparer.Ordinal))
        {
            var deliberate = group.Key.Status is >= 200 and < 300 ? "success"
                : group.Key.Status is 409 or 429 && group.Key.Code is not null && DeliberateCodes.Contains(group.Key.Code) ? "yes" : "NO";
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"| {group.Key.Status} | {group.Key.Code ?? ""} | {group.Count()} | {100.0 * group.Count() / total:F3} % | {deliberate} |"));
        }
        return string.Join('\n', lines);
    }
}
