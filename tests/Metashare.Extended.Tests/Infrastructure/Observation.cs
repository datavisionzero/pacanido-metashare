using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Captures every log entry of the in-process server at every level, including structured values, scopes, and
/// exceptions, independently of the console filters. Install it with <see cref="TestShareOptions.ConfigureServices"/>.
/// </summary>
public sealed class LogCapture : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<CapturedLogEntry> _entries = new();
    private IExternalScopeProvider? _scopes;

    public int Count => _entries.Count;

    /// <summary>Every entry with its level, category, rendered message, structured values, scopes, and exception.</summary>
    public IReadOnlyList<CapturedLogEntry> Entries => [.. _entries];

    public string Text => string.Join('\n', _entries.Select(e => e.Text));

    public void Install(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider>(this);
        // A provider-specific rule takes precedence over the general filters, so this provider sees everything while
        // the console keeps its usual levels.
        services.Configure<LoggerFilterOptions>(o => o.Rules.Add(new LoggerFilterRule(typeof(LogCapture).FullName, null, LogLevel.Trace, null)));
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => owner._scopes?.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var entry = new StringBuilder().Append(logLevel).Append(' ').Append(category).Append(' ').Append(formatter(state, exception));
            string? template = null;
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                foreach (var (key, value) in values)
                {
                    entry.Append(" |").Append(key).Append('=').Append(Describe(value));
                    if (key == "{OriginalFormat}" && value is string format)
                    {
                        template = format;
                    }
                }
            }
            owner._scopes?.ForEachScope((scope, builder) => builder.Append(" |scope=").Append(Describe(scope)), entry);
            if (exception is not null)
            {
                entry.Append(" |exception=").Append(exception);
            }
            owner._entries.Enqueue(new CapturedLogEntry(logLevel, category, eventId, template, entry.ToString()));
        }

        private static string Describe(object? value) => value switch
        {
            null => "",
            string text => text,
            IEnumerable<KeyValuePair<string, object?>> pairs => string.Join(",", pairs.Select(p => $"{p.Key}={p.Value}")),
            IEnumerable items => string.Join(",", items.Cast<object?>()),
            _ => value.ToString() ?? "",
        };
    }
}

/// <summary>
/// One captured log entry. <see cref="Template"/> is the message template when the entry was written with one, which
/// names the log statement without any of its values. <see cref="Text"/> holds everything the entry carried.
/// </summary>
public sealed record CapturedLogEntry(LogLevel Level, string Category, EventId EventId, string? Template, string Text);

/// <summary>Records the instrument names and tags of every metric measurement in the process while it is alive.</summary>
public sealed class MetricCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<string> _measurements = new();

    public MetricCapture()
    {
        _listener.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
        _listener.SetMeasurementEventCallback<long>((i, _, tags, _) => Record(i, tags));
        _listener.SetMeasurementEventCallback<int>((i, _, tags, _) => Record(i, tags));
        _listener.SetMeasurementEventCallback<double>((i, _, tags, _) => Record(i, tags));
        _listener.SetMeasurementEventCallback<float>((i, _, tags, _) => Record(i, tags));
        _listener.SetMeasurementEventCallback<decimal>((i, _, tags, _) => Record(i, tags));
        _listener.SetMeasurementEventCallback<short>((i, _, tags, _) => Record(i, tags));
        _listener.SetMeasurementEventCallback<byte>((i, _, tags, _) => Record(i, tags));
        _listener.Start();
    }

    public int Count => _measurements.Count;

    public string Text => string.Join('\n', _measurements);

    public void Dispose() => _listener.Dispose();

    private void Record(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var entry = new StringBuilder().Append(instrument.Meter.Name).Append(' ').Append(instrument.Name);
        foreach (var (key, value) in tags)
        {
            entry.Append(' ').Append(key).Append('=').Append(value);
        }
        _measurements.Enqueue(entry.ToString());
    }
}

/// <summary>Reads stored and cached state as text for privacy checks.</summary>
public static class StateInspection
{
    /// <summary>Every row of every table in the share's database, as text, one table per entry.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> DumpTablesAsync(TestDatabase database, params string[] exclude)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY 1", connection))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in tables.Where(t => !exclude.Contains(t)))
        {
            // Table names come from the catalog, not from input.
            await using var dump = new NpgsqlCommand($"SELECT coalesce(string_agg(t::text, E'\\n' ORDER BY t::text), '') FROM \"{table}\" t", connection);
            result[table] = (string)(await dump.ExecuteScalarAsync())!;
        }
        return result;
    }

    /// <summary>The keys of the server's in-memory caches and throttles.</summary>
    public static IReadOnlyList<string> CacheKeys(IServiceProvider services)
    {
        var keys = new List<string>();
        foreach (var singleton in new object?[] { services.GetService<Server.Features.Access.AttemptThrottle>(), services.GetService<IMemoryCache>() })
        {
            switch (singleton)
            {
                case MemoryCache cache:
                    keys.AddRange(cache.Keys.Select(k => k.ToString() ?? ""));
                    break;
                case not null:
                    foreach (var field in singleton.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
                    {
                        if (field.GetValue(singleton) is IDictionary dictionary)
                        {
                            keys.AddRange(dictionary.Keys.Cast<object>().Select(k => k.ToString() ?? ""));
                        }
                    }
                    break;
            }
        }
        return keys;
    }
}
