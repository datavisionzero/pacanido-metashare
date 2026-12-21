using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Metashare.Extended.Tests.Client;

/// <summary>
/// A disposable installation of the real pinned pacanido server, built unmodified from the pinned commit
/// by <c>scripts/build-pacanido-client.sh</c>. It runs in a container on the host network, so it reaches the share's
/// loopback proxy with plain HTTP, which pacanido accepts only on loopback. Its data lives in a tmpfs of the container
/// and its media folder is a temporary host directory with synthetic files, mounted read-only. The harness drives it
/// through pacanido's own HTTP admin API as its administrator; <see cref="SqlAsync"/> reads its SQLite database inside the
/// container, and adjusts the scanner and sync due times in accelerated scenarios. The real-time test keeps the sync schedule.
/// </summary>
public sealed class PacanidoInstance : IAsyncDisposable
{
    /// <summary>The image tag of the pinned client, as <c>scripts/build-pacanido-client.sh</c> prints it.</summary>
    private const string ImageVariable = "METASHARE_TEST_PACANIDO_IMAGE";

    /// <summary>The first loopback port of the range the client suite uses for pacanido instances and the share's proxy.</summary>
    private const string PortVariable = "METASHARE_TEST_CLIENT_PORT";

    /// <summary>The run ID that <c>scripts/extended-tests.sh client</c> sets, so its cleanup removes only its own containers.</summary>
    private const string RunVariable = "METASHARE_TEST_CLIENT_RUN";

    // This is the assembly version. The build script pins the compatible revision separately.
    private const string Version = "0.5.0";

    private static int _nextPort = -1;

    private readonly HttpClient _http;
    private readonly string _password;
    private string? _token;

    private PacanidoInstance(string container, Uri address, string media, string password)
    {
        Container = container;
        MediaDirectory = media;
        _password = password;
        _http = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(60) };
    }

    private string Container { get; }

    /// <summary>The host directory mounted read-only as <c>/media</c>.</summary>
    public string MediaDirectory { get; }

    /// <summary>
    /// Starts a fresh installation with an empty data directory and an administrator, checks that it reports the pinned
    /// version, and signs in.
    /// </summary>
    public static async Task<PacanidoInstance> StartAsync()
    {
        var image = Environment.GetEnvironmentVariable(ImageVariable);
        Assert.False(string.IsNullOrEmpty(image), $"Set {ImageVariable}, or run scripts/extended-tests.sh client.");
        var port = NextPort();
        var address = $"http://127.0.0.1:{port}";
        var media = Directory.CreateTempSubdirectory("metashare-client-media-").FullName;
        // The container runs as 1000:1000 and only reads the media folder.
        SetMode(media, 0b111_101_101);
        var name = "metashare-client-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(5));
        var password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var run = Environment.GetEnvironmentVariable(RunVariable);
        var (code, output) = await DockerAsync(
            ["run", "--detach", "--name", name, "--network", "host", "--label", "metashare.test=client",
             "--label", "metashare.test.run=" + (string.IsNullOrEmpty(run) ? "manual" : run),
             // The image probes port 8080. With host networking that could be an unrelated service.
             "--health-cmd", $"python3 -I -c \"import urllib.request; urllib.request.urlopen('{address}/api/discovery', timeout=4)\"",
             "--tmpfs", "/data:mode=1777", "--volume", $"{media}:/media:ro",
             "--env", "PACANIDO_ADMIN_PASSWORD", "--env", "PACANIDO_PLUGIN_PATHS=", "--env", "PACANIDO_SAFE_MODE=0",
             // .NET connects through dual-mode IPv6 sockets, which the loopback bridge of OrbStack and Docker Desktop
             // from a host-network container to the host refuses; IPv4 sockets reach the share. A runtime setting only.
             "--env", "DOTNET_SYSTEM_NET_DISABLEIPV6=1",
             "--entrypoint", "sh", image, "-c",
             "printf '%s\\n' \"$PACANIDO_ADMIN_PASSWORD\" | dotnet Pacanido.dll create-admin operator >/dev/null"
                + $" && exec dotnet Pacanido.dll --urls {address}"],
            environment: new() { ["PACANIDO_ADMIN_PASSWORD"] = password });
        Assert.True(code == 0, $"pacanido did not start: {output}");
        var instance = new PacanidoInstance(name, new Uri(address), media, password);
        try
        {
            await instance.WaitUntilReadyAsync();
            Assert.Equal(Version, await instance.ServerVersionAsync());
            var login = await instance.CallAsync(HttpMethod.Post, "api/login", new { username = "operator", password });
            instance._token = login!["token"]!.GetValue<string>();
            return instance;
        }
        catch
        {
            await instance.DisposeAsync();
            throw;
        }
    }

    /// <summary>The pacanido version the running server reports.</summary>
    private async Task<string> ServerVersionAsync() => (await CallAsync(HttpMethod.Get, "api/discovery"))!["version"]!.GetValue<string>();

    /// <summary>Require success without including a private response body in the test report.</summary>
    public async Task<JsonNode?> CallAsync(HttpMethod method, string path, object? body = null)
    {
        var (status, text) = await SendAsync(method, path, body);
        Assert.True((int)status is >= 200 and < 300, $"pacanido {method} {path} answered {(int)status}.");
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    public async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path.TrimStart('/'));
        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }
        if (body is not null)
        {
            request.Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        using var response = await _http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Runs one SQL statement against pacanido's database inside the container and returns the rows.</summary>
    public async Task<JsonArray> SqlAsync(string sql, params object?[] args)
    {
        const string script = "import json,sqlite3,sys\n"
            + "q=json.load(sys.stdin)\n"
            + "db=sqlite3.connect('/data/pacanido.sqlite',timeout=30)\n"
            + "rows=db.execute(q['sql'],q['args']).fetchall()\n"
            + "db.commit()\n"
            + "print(json.dumps(rows))\n";
        var (code, output) = await DockerAsync(["exec", "-i", Container, "python3", "-I", "-c", script],
            standardInput: JsonSerializer.Serialize(new { sql, args }));
        Assert.True(code == 0, $"SQL failed: {Shorten(output)}");
        return JsonNode.Parse(output.Split('\n', 2)[0])!.AsArray();
    }

    /// <summary>
    /// Waits until this container reaches <paramref name="url"/> with any HTTP answer. A host-network container may see
    /// a new loopback listener of a Docker Desktop or OrbStack host only after a moment.
    /// </summary>
    public async Task WaitUntilReachableAsync(string url)
    {
        const string script = "import sys,urllib.request,urllib.error\n"
            + "try:\n    urllib.request.urlopen(sys.argv[1],timeout=5)\n"
            + "except urllib.error.HTTPError:\n    pass\n";
        var end = DateTime.UtcNow + TimeSpan.FromMinutes(1);
        while (true)
        {
            var (code, output) = await DockerAsync(["exec", Container, "python3", "-I", "-c", script, url]);
            if (code == 0)
            {
                return;
            }
            Assert.True(DateTime.UtcNow < end, $"pacanido cannot reach the share: {Shorten(output)}");
            await Task.Delay(1000);
        }
    }

    /// <summary>Skips the scanner's one-minute settling interval for the files it has seen, as pacanido's tests do.</summary>
    public async Task SettleAsync(int files)
    {
        await WaitAsync(async () => (await SqlAsync("SELECT count(*) FROM files"))[0]![0]!.GetValue<int>() >= files,
            $"pacanido to see {files} files");
        await SqlAsync("UPDATE files SET observed=observed-60");
    }

    /// <summary>Polls until the check holds, up to the timeout.</summary>
    public static async Task WaitAsync(Func<Task<bool>> check, string what, TimeSpan? timeout = null)
    {
        var end = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(3));
        while (DateTime.UtcNow < end)
        {
            if (await check())
            {
                return;
            }
            await Task.Delay(500);
        }
        Assert.Fail($"Timed out waiting for {what}.");
    }

    /// <summary>The container log, for the test output when a step fails. It holds no secret of the harness.</summary>
    private async Task<string> LogsAsync()
    {
        var (_, output) = await DockerAsync(["logs", "--tail", "200", Container]);
        return output.Replace(_password, "[password]", StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates a deterministic file large enough for OSHash. pacanido can match it even when video analysis fails.
    /// </summary>
    public string AddMediaFile(string relativePath, int seed)
    {
        var bytes = new byte[160 * 1024];
        new Random(seed).NextBytes(bytes);
        return WriteMediaFile(relativePath, bytes);
    }

    /// <summary>Use the pinned server image's FFmpeg to generate a short clip for a real playback request.</summary>
    public async Task<string> AddPlayableFileAsync(string relativePath)
    {
        var (code, _) = await DockerAsync(["exec", Container, "ffmpeg", "-v", "error", "-f", "lavfi", "-i",
            "testsrc2=size=640x360:rate=24", "-t", "3", "-c:v", "libx264", "-preset", "ultrafast", "-y", "/tmp/clip.mp4"]);
        Assert.Equal(0, code);
        var clip = Path.Combine(MediaDirectory, "clip.tmp");
        var (copy, _) = await DockerAsync(["cp", $"{Container}:/tmp/clip.mp4", clip]);
        Assert.Equal(0, copy);
        var bytes = await File.ReadAllBytesAsync(clip);
        File.Delete(clip);
        return WriteMediaFile(relativePath, bytes);
    }

    private string WriteMediaFile(string relativePath, byte[] bytes)
    {
        var path = Path.Combine(MediaDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SetMode(Path.GetDirectoryName(path)!, 0b111_101_101);
        File.WriteAllBytes(path, bytes);
        SetMode(path, 0b110_100_100);
        return OsHash(bytes);
    }

    /// <summary>Exercise Direct Play without including the stream ticket in test output.</summary>
    public async Task AssertPlaysAsync(string library, string video, string relativePath)
    {
        var root = $"api/media/libraries/{library}";
        var versions = await CallAsync(HttpMethod.Get, $"{root}/videos/{video}/versions");
        var file = Assert.Single(versions!.AsArray())!["id"]!.GetValue<string>();
        var playback = await CallAsync(HttpMethod.Post, $"{root}/files/{file}/play");
        using var request = new HttpRequestMessage(HttpMethod.Get, playback!["url"]!.GetValue<string>());
        request.Headers.Range = new RangeHeaderValue(0, 1023);
        using var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        var clip = await File.ReadAllBytesAsync(Path.Combine(MediaDirectory, relativePath));
        Assert.Equal(clip[..1024], await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>OSHash: the file size plus the little-endian 64-bit words of the first and last 64 KiB, as 16 hex digits.</summary>
    private static string OsHash(byte[] bytes)
    {
        const int block = 65536;
        Assert.True(bytes.Length >= 2 * block, "OSHash needs at least 128 KiB.");
        var sum = (ulong)bytes.Length;
        foreach (var offset in new[] { 0, bytes.Length - block })
        {
            for (var i = 0; i < block; i += 8)
            {
                sum = unchecked(sum + BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset + i, 8)));
            }
        }
        return sum.ToString("x16", CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        if (Environment.GetEnvironmentVariable("METASHARE_TEST_KEEP_CLIENT") == "1")
        {
            return;
        }
        await DockerAsync(["rm", "--force", "--volumes", Container]);
        try
        {
            Directory.Delete(MediaDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task WaitUntilReadyAsync()
    {
        var end = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        while (DateTime.UtcNow < end)
        {
            try
            {
                var (status, _) = await SendAsync(HttpMethod.Get, "api/discovery");
                if (status == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }
            var (_, state) = await DockerAsync(["inspect", "--format", "{{.State.Running}}", Container]);
            Assert.True(state.Trim() == "true", $"pacanido stopped: {await LogsAsync()}");
            await Task.Delay(500);
        }
        Assert.Fail($"pacanido did not answer: {await LogsAsync()}");
    }

    /// <summary>
    /// The next port of the suite's range (default 5540-5559): each instance gets its own, and a port that is already
    /// taken on the host is skipped.
    /// </summary>
    internal static int NextPort()
    {
        var first = int.TryParse(Environment.GetEnvironmentVariable(PortVariable), CultureInfo.InvariantCulture, out var chosen) ? chosen : 5540;
        Interlocked.CompareExchange(ref _nextPort, first, -1);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var port = first + ((Interlocked.Increment(ref _nextPort) - first - 1) % 20);
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();
                return port;
            }
            catch (SocketException)
            {
            }
        }
        throw new InvalidOperationException("No free port in the client suite's range.");
    }

    internal static async Task<(int Code, string Output)> DockerAsync(
        IEnumerable<string> arguments, string? standardInput = null, Dictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = standardInput is not null,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        foreach (var (key, value) in environment ?? [])
        {
            start.Environment[key] = value;
        }
        using var process = Process.Start(start)!;
        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(standardInput);
            process.StandardInput.Close();
        }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await process.WaitForExitAsync(timeout.Token);
        var error = await stderr;
        return (process.ExitCode, await stdout + (error.Length > 0 ? "\n" + error : ""));
    }

    /// <summary>Makes a file or folder readable for the container's user. The suite needs a Unix Docker host anyway.</summary>
    private static void SetMode(string path, int mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, (UnixFileMode)mode);
        }
    }

    private static string Shorten(string text) => text.Length > 2000 ? text[..2000] + "…" : text;
}
