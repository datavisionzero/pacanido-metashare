using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Metashare.Extended.Tests.Load;

/// <summary>
/// Scans every log entry the server writes at its production levels as it is written, and keeps only counts. A long
/// load run writes far too much to hold in memory. It looks for any of the scenario's credentials and for any OSHash
/// that the scenario sent as an unknown lookup; it never stores or prints either.
/// </summary>
public sealed partial class StreamingLogScan(IReadOnlyCollection<string> credentials, ConcurrentDictionary<string, byte> unknownHashes) : ILoggerProvider
{
    private long _entries;
    private long _characters;
    private long _credentialHits;
    private long _unknownHashHits;
    private readonly ConcurrentDictionary<string, long> _problems = new(StringComparer.Ordinal);

    public long Entries => Interlocked.Read(ref _entries);

    public long Characters => Interlocked.Read(ref _characters);

    public long CredentialHits => Interlocked.Read(ref _credentialHits);

    public long UnknownHashHits => Interlocked.Read(ref _unknownHashHits);

    /// <summary>
    /// Warnings and errors by shape: level, category, message template, and the failure description the server logs
    /// (exception types and SQL states). Templates and types hold no request data.
    /// </summary>
    public IReadOnlyDictionary<string, long> Problems => _problems;

    /// <summary>Registers the scan with the server's own production filters (MetashareHost.ConfigureLogging).</summary>
    public void Install(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider>(this);
        var provider = typeof(StreamingLogScan).FullName;
        services.Configure<LoggerFilterOptions>(o =>
        {
            o.Rules.Add(new LoggerFilterRule(provider, null, LogLevel.Information, null));
            o.Rules.Add(new LoggerFilterRule(provider, "Microsoft.AspNetCore", LogLevel.Warning, null));
            o.Rules.Add(new LoggerFilterRule(provider, "Microsoft.EntityFrameworkCore", LogLevel.Warning, null));
            o.Rules.Add(new LoggerFilterRule(provider, "Microsoft.Hosting.Lifetime", LogLevel.Information, null));
            o.Rules.Add(new LoggerFilterRule(provider, "Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager", LogLevel.Error, null));
        });
    }

    public ILogger CreateLogger(string categoryName) => new ScanningLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Scan(string category, string text)
    {
        Interlocked.Increment(ref _entries);
        Interlocked.Add(ref _characters, category.Length + text.Length);
        foreach (var credential in credentials)
        {
            if (text.Contains(credential, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _credentialHits);
            }
        }
        foreach (Match match in HexToken().Matches(text))
        {
            if (unknownHashes.ContainsKey(match.Value.ToLowerInvariant()))
            {
                Interlocked.Increment(ref _unknownHashHits);
            }
        }
    }

    [GeneratedRegex("[0-9A-Fa-f]{16}")]
    private static partial Regex HexToken();

    private sealed class ScanningLogger(StreamingLogScan scan, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                // The structured values too, in case a template leaves one out of the message.
                text += "|" + string.Join("|", values.Select(v => $"{v.Key}={v.Value}"));
            }
            if (exception is not null)
            {
                text += "|" + exception;
            }
            scan.Scan(category, text);
            if (logLevel >= LogLevel.Warning)
            {
                var fields = state as IEnumerable<KeyValuePair<string, object?>>;
                var template = fields?.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value as string ?? eventId.Name ?? "(no template)";
                var failure = fields?.FirstOrDefault(v => v.Key == "Failure").Value as string;
                var shape = $"{logLevel} {category}: {template}{(failure is null ? "" : $" [{failure}]")}{(exception is null ? "" : $" ({exception.GetType().Name})")}";
                scan._problems.AddOrUpdate(shape, 1, (_, n) => n + 1);
            }
        }
    }
}
