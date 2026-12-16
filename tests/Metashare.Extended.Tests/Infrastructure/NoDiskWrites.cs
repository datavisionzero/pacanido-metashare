using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace Metashare.Extended.Tests.Infrastructure;

/// <summary>
/// Watches the temp folder, the working directory, and the share's content root while an image passes through the
/// server, then checks that no file written meanwhile holds a piece of the given bytes and that the content root and
/// working directory gained no file at all (vision: member images never touch the server's disk). Unrelated files of
/// parallel tests may appear in the temp folder; only their content is checked.
/// </summary>
public sealed class NoDiskWrites : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers;
    private readonly ConcurrentDictionary<string, byte> _touched = new(StringComparer.Ordinal);
    private readonly List<string> _roots;
    private readonly HashSet<string> _before;

    private NoDiskWrites(TestShare share)
    {
        var watched = new[]
        {
            Path.GetTempPath(),
            Directory.GetCurrentDirectory(),
            share.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>().ContentRootPath,
        }.Select(Path.GetFullPath).Distinct().ToList();
        _watchers = [.. watched.Select(path =>
        {
            var watcher = new FileSystemWatcher(path) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            watcher.Created += (_, e) => _touched.TryAdd(e.FullPath, 0);
            watcher.Changed += (_, e) => _touched.TryAdd(e.FullPath, 0);
            watcher.Renamed += (_, e) => _touched.TryAdd(e.FullPath, 0);
            watcher.EnableRaisingEvents = true;
            return watcher;
        })];
        // The temp folder can be large and busy; it is checked through the watcher only.
        var temp = Path.GetFullPath(Path.GetTempPath());
        _roots = [.. watched.Where(p => !p.StartsWith(temp, StringComparison.Ordinal) && !temp.StartsWith(p, StringComparison.Ordinal))];
        _before = _roots.SelectMany(Files).ToHashSet(StringComparer.Ordinal);
    }

    public static NoDiskWrites Start(TestShare share) => new(share);

    /// <summary>Stops watching and asserts that no new file contains a 256-byte sample from the middle of any of <paramref name="contents"/>.</summary>
    public async Task AssertNoneContainAsync(params byte[][] contents)
    {
        await Task.Delay(500);
        Dispose();
        var samples = contents.Where(c => c.Length >= 64).Select(c => c.AsMemory(c.Length / 2, Math.Min(256, c.Length / 2))).ToList();
        foreach (var path in _touched.Keys.Concat(_roots.SelectMany(Files).Where(f => !_before.Contains(f))).Distinct())
        {
            if (!File.Exists(path) || new FileInfo(path).Length is < 64 or > 64L * 1024 * 1024)
            {
                continue;
            }
            byte[] content;
            try
            {
                content = await File.ReadAllBytesAsync(path);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var sample in samples)
            {
                Assert.True(content.AsSpan().IndexOf(sample.Span) < 0, $"A file written during the upload contains image bytes: {path}");
            }
        }
        foreach (var root in _roots)
        {
            Assert.DoesNotContain(Files(root), f => !_before.Contains(f));
        }
    }

    public void Dispose() => _watchers.ForEach(w => w.Dispose());

    private static IEnumerable<string> Files(string root)
    {
        try
        {
            return [.. Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })];
        }
        catch (IOException)
        {
            return [];
        }
    }
}
