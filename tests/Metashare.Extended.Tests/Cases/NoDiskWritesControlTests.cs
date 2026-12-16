using Metashare.Extended.Tests.Infrastructure;
using Xunit.Sdk;

namespace Metashare.Extended.Tests.Cases;

/// <summary>
/// Control for the disk watcher that proves uploads never touch the server's disk (M3-20): a temporary file written and
/// deleted at once while the watcher runs must fail the check, as must a file left behind, and a quiet folder must pass.
/// Without this control a watcher that only examines files still present at the end would pass an upload that buffers
/// to a temporary file.
/// </summary>
[Collection(NoDiskWritesCollection.Name)]
public sealed class NoDiskWritesControlTests
{
    [Fact]
    [Trait("Case", "M3-20")]
    public async Task The_watcher_fails_on_a_temporary_file_that_was_written_and_deleted_at_once()
    {
        // The test process writes temporary files to its own folder, as the share does.
        Assert.StartsWith(PrivateTempFolder.Path, Path.GetFullPath(Path.GetTempPath()), StringComparison.Ordinal);

        using (var quiet = NoDiskWrites.StartIn(PrivateTempFolder.Path))
        {
            await quiet.AssertNothingWrittenAsync();
        }

        using (var watch = NoDiskWrites.StartIn(PrivateTempFolder.Path))
        {
            var path = Path.GetTempFileName();
            await File.WriteAllBytesAsync(path, new byte[4096]);
            File.Delete(path);
            Assert.False(File.Exists(path));
            var failure = await Assert.ThrowsAsync<TrueException>(watch.AssertNothingWrittenAsync);
            Assert.Contains(Path.GetFileName(path), failure.Message, StringComparison.Ordinal);
        }

        var folder = Directory.CreateTempSubdirectory("control-").FullName;
        try
        {
            using var watch = NoDiskWrites.StartIn(folder);
            var leftBehind = Path.Combine(folder, "nested", "buffer.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(leftBehind)!);
            await File.WriteAllBytesAsync(leftBehind, new byte[16]);
            var failure = await Assert.ThrowsAsync<TrueException>(watch.AssertNothingWrittenAsync);
            Assert.Contains("buffer.bin", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
