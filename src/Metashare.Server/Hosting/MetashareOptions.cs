using System.Globalization;
using System.Net;
using Npgsql;

namespace Metashare.Server.Hosting;

/// <summary>
/// Server configuration from environment variables with the prefix <c>METASHARE_</c>. Secrets can also be read from a
/// file named by the same variable with the suffix <c>_FILE</c>, for example <c>METASHARE_DATABASE_PASSWORD_FILE</c>.
/// Configuration keys omit the prefix, so <c>METASHARE_PUBLIC_URL</c> is the key <c>PUBLIC_URL</c>.
/// </summary>
public sealed class MetashareOptions
{
    public const string EnvironmentPrefix = "METASHARE_";

    public required string DatabaseHost { get; init; }

    public required int DatabasePort { get; init; }

    public required string DatabaseName { get; init; }

    public required string DatabaseUser { get; init; }

    public string? DatabasePassword { get; init; }

    public required TimeSpan DatabaseStartupTimeout { get; init; }

    /// <summary>
    /// The most PostgreSQL connections this process opens at once (decision record 0031). Requests beyond it wait for a
    /// free connection instead of failing. It stays well below PostgreSQL's default <c>max_connections</c> of 100, so the
    /// command line, a backup, and maintenance still get a connection while the server is busy.
    /// </summary>
    public int DatabaseMaxConnections { get; init; } = DefaultDatabaseMaxConnections;

    public const int DefaultDatabaseMaxConnections = 50;

    /// <summary>The public root address of the share, used for invitation links and the API base URL.</summary>
    public required Uri PublicUrl { get; init; }

    public bool PublicUrlConfigured { get; init; }

    public required int HttpPort { get; init; }

    /// <summary>Directory of the built web app. The server starts without it and serves only the APIs.</summary>
    public required string WebRoot { get; init; }

    /// <summary>
    /// A setup code from the deployment configuration. It must have at least <see cref="MinSetupCodeLength"/> characters
    /// without spaces; a weaker code stops startup. Without one the server generates a strong code.
    /// </summary>
    public string? SetupCode { get; init; }

    public const int MinSetupCodeLength = 16;

    public IReadOnlyList<IPAddress> TrustedProxies { get; init; } = [];

    public IReadOnlyList<System.Net.IPNetwork> TrustedNetworks { get; init; } = [];

    public required bool WorkerEnabled { get; init; }

    public required TimeSpan WorkerPollInterval { get; init; }

    /// <summary>The readiness URL that <c>status</c> queries.</summary>
    public required Uri StatusUrl { get; init; }

    public bool SecureCookies => PublicUrl.Scheme == Uri.UriSchemeHttps;

    /// <summary>The base URL that API clients append <c>v1/...</c> to.</summary>
    public Uri ApiBaseUrl => new(PublicUrl, "api/");

    public string ConnectionString => new NpgsqlConnectionStringBuilder
    {
        Host = DatabaseHost,
        Port = DatabasePort,
        Database = DatabaseName,
        Username = DatabaseUser,
        Password = DatabasePassword,
        ApplicationName = "metashare",
        IncludeErrorDetail = false,
        MaxPoolSize = DatabaseMaxConnections,
    }.ConnectionString;

    public static MetashareOptions Load(IConfiguration configuration)
    {
        var port = ReadInt(configuration, "HTTP_PORT", 8080);
        var publicUrlText = configuration["PUBLIC_URL"];
        var publicUrl = ParsePublicUrl(publicUrlText) ?? new Uri($"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}/");
        var (proxies, networks) = ParseProxies(configuration["TRUSTED_PROXIES"]);
        var statusUrl = configuration["STATUS_URL"] is { Length: > 0 } s
            ? new Uri(s)
            : new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/readyz");

        return new MetashareOptions
        {
            DatabaseHost = configuration["DATABASE_HOST"] is { Length: > 0 } host ? host : "postgres",
            DatabasePort = ReadInt(configuration, "DATABASE_PORT", 5432),
            DatabaseName = configuration["DATABASE_NAME"] is { Length: > 0 } db ? db : "metashare",
            DatabaseUser = configuration["DATABASE_USER"] is { Length: > 0 } user ? user : "metashare",
            DatabasePassword = ReadSecret(configuration, "DATABASE_PASSWORD"),
            DatabaseStartupTimeout = TimeSpan.FromSeconds(ReadInt(configuration, "DATABASE_STARTUP_TIMEOUT_SECONDS", 60)),
            DatabaseMaxConnections = ReadInt(configuration, "DATABASE_MAX_CONNECTIONS", DefaultDatabaseMaxConnections),
            PublicUrl = publicUrl,
            PublicUrlConfigured = publicUrlText is { Length: > 0 },
            HttpPort = port,
            WebRoot = configuration["WEB_ROOT"] is { Length: > 0 } root ? root : Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            SetupCode = ValidateSetupCode(ReadSecret(configuration, "SETUP_CODE")?.Trim() is { Length: > 0 } code ? code : null),
            TrustedProxies = proxies,
            TrustedNetworks = networks,
            WorkerEnabled = !string.Equals(configuration["WORKER_ENABLED"], "false", StringComparison.OrdinalIgnoreCase),
            WorkerPollInterval = TimeSpan.FromSeconds(ReadInt(configuration, "WORKER_POLL_SECONDS", 5)),
            StatusUrl = statusUrl,
        };
    }

    /// <summary>Reads a secret from <c>KEY</c> or from the file named by <c>KEY_FILE</c>. The value is never logged.</summary>
    public static string? ReadSecret(IConfiguration configuration, string key)
    {
        if (configuration[key] is { Length: > 0 } direct)
        {
            return direct;
        }
        if (configuration[key + "_FILE"] is { Length: > 0 } file)
        {
            try
            {
                return File.ReadAllText(file).TrimEnd('\r', '\n');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"The file named by {EnvironmentPrefix}{key}_FILE cannot be read.", ex);
            }
        }
        return null;
    }

    private static string? ValidateSetupCode(string? code)
    {
        if (code is not null && (code.Length < MinSetupCodeLength || code.Any(char.IsWhiteSpace)))
        {
            // The message never contains the code itself.
            throw new InvalidOperationException(
                $"The setup code from {EnvironmentPrefix}SETUP_CODE or {EnvironmentPrefix}SETUP_CODE_FILE is too weak. Use at least "
                + $"{MinSetupCodeLength} characters without spaces, or leave it empty so the server generates one.");
        }
        return code;
    }

    private static int ReadInt(IConfiguration configuration, string key, int fallback)
    {
        var text = configuration[key];
        if (string.IsNullOrEmpty(text))
        {
            return fallback;
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new InvalidOperationException($"{EnvironmentPrefix}{key} must be a positive whole number.");
    }

    private static Uri? ParsePublicUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.AbsolutePath.Trim('/').Length > 0
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException(
                $"{EnvironmentPrefix}PUBLIC_URL must be the root address of the share, for example https://metashare.example.com/.");
        }
        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
    }

    private static (IReadOnlyList<IPAddress>, IReadOnlyList<System.Net.IPNetwork>) ParseProxies(string? text)
    {
        var proxies = new List<IPAddress>();
        var networks = new List<System.Net.IPNetwork>();
        foreach (var part in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Contains('/', StringComparison.Ordinal) && System.Net.IPNetwork.TryParse(part, out var network))
            {
                networks.Add(network);
            }
            else if (IPAddress.TryParse(part, out var address))
            {
                proxies.Add(address);
            }
            else
            {
                throw new InvalidOperationException($"{EnvironmentPrefix}TRUSTED_PROXIES contains an invalid address or network: {part}");
            }
        }
        return (proxies, networks);
    }
}
