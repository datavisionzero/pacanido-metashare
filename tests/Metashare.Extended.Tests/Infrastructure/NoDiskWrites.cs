using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Watches the test process's temp folder, the working directory, and the share's content root while an image passes
/// through the server, and fails on any file or directory created, changed, or renamed there meanwhile, whether it is
/// still present at the end or was deleted at once (vision: member images never touch the server's disk).
/// <para>
/// The temp folder is private to this test process (<see cref="PrivateTempFolder"/>), so files of other processes on
/// the machine never appear in it. Tests that use this watcher belong to <see cref="NoDiskWritesCollection"/>, which
/// runs alone, so no parallel test of this process writes there either.
/// </para>
/// </summary>
public sealed class NoDiskWrites : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers;
    private readonly ConcurrentDictionary<string, string> _touched = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly List<string> _roots;
    private readonly HashSet<string> _before;
    private bool _disposed;

    private NoDiskWrites(IEnumerable<string> roots)
    {
        _roots = [.. roots.Select(Path.GetFullPath).Distinct()];
        _watchers = [.. _roots.Select(path =>
        {
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            watcher.Created += (_, e) => _touched.TryAdd(e.FullPath, "created");
            watcher.Changed += (_, e) => _touched.TryAdd(e.FullPath, "changed");
            watcher.Deleted += (_, e) => _touched.TryAdd(e.FullPath, "deleted");
            watcher.Renamed += (_, e) => _touched.TryAdd(e.FullPath, "renamed");
            // A lost event could hide a write, so an overflow fails the check as well.
            watcher.Error += (_, e) => _errors.Enqueue(e.GetException().Message);
            watcher.EnableRaisingEvents = true;
            return watcher;
        })];
        _before = _roots.SelectMany(Entries).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Watches the temp folder, the working directory, and the content root of <paramref name="share"/>.</summary>
    public static NoDiskWrites Start(TestShare share) => new(
    [
        PrivateTempFolder.Path,
        Path.GetTempPath(),
        Directory.GetCurrentDirectory(),
        share.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>().ContentRootPath,
    ]);

    /// <summary>Watches only the given folders; the control test uses this.</summary>
    public static NoDiskWrites StartIn(params string[] roots) => new(roots);

    /// <summary>
    /// Stops watching and asserts that nothing was written under the watched folders: no event arrived, and no entry
    /// exists that was not there at the start.
    /// </summary>
    public async Task AssertNothingWrittenAsync()
    {
        // FSEvents and inotify deliver with a short delay.
        await Task.Delay(1000);
        Dispose();
        var written = _touched.Select(t => $"{t.Value}: {t.Key}")
            .Concat(_roots.SelectMany(Entries).Where(f => !_before.Contains(f)).Select(f => $"present: {f}"))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(_errors.IsEmpty, "The file watcher lost events: " + string.Join("; ", _errors));
        Assert.True(written.Count == 0, "Files were written to disk while an image passed through the server:\n" + string.Join("\n", written));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _watchers.ForEach(w => w.Dispose());
    }

    private static IEnumerable<string> Entries(string root)
    {
        try
        {
            return [.. Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })];
        }
        catch (IOException)
        {
            return [];
        }
    }
}

/// <summary>The tests that watch the disk run alone, so no other test of this process writes while they watch.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NoDiskWritesCollection
{
    public const string Name = "no disk writes";
}

/// <summary>
/// Gives this test process a temp folder of its own before anything reads the temp path, so that ASP.NET Core's request
/// buffering, which caches the folder on first use, and every other <see cref="System.IO.Path.GetTempPath"/> caller of the
/// share write there and nowhere else. Other processes on the machine keep their own temp folder, so the disk watcher
/// sees only this process.
/// </summary>
public static class PrivateTempFolder
{
    public static string Path { get; private set; } = System.IO.Path.GetTempPath();

    [ModuleInitializer]
    internal static void Initialize()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"metashare-extended-{Environment.ProcessId}");
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("TMPDIR", folder);
        Environment.SetEnvironmentVariable("TMP", folder);
        Environment.SetEnvironmentVariable("TEMP", folder);
        Environment.SetEnvironmentVariable("ASPNETCORE_TEMP", folder);
        Path = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath());
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        };
    }
}
