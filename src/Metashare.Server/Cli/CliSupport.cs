using System.Text.Json;
using System.Text.Json.Serialization;
using Metashare.Core.Errors;
using Metashare.Server.Data.Migrations;
using Metashare.Server.Hosting;
using Npgsql;

namespace Metashare.Server.Cli;

/// <summary>Exit codes shared by all CLI commands. Documented in the README.</summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int InvalidInput = 2;
    public const int SetupAlreadyComplete = 3;
    public const int NotReady = 4;
    public const int SetupCodeRejected = 5;
    public const int AwaitingSetup = 6;
    public const int NotAvailable = 7;
    public const int BackupDamaged = 8;
    public const int BackupIncompatible = 9;
    public const int ConfirmationRequired = 10;
    public const int ShareInUse = 11;
}

/// <summary>Where a CLI invocation reads and writes. Tests supply their own writers, configuration, and HTTP handler.</summary>
public sealed class CliEnvironment
{
    public required TextWriter Out { get; init; }

    public required TextWriter Error { get; init; }

    public required TextReader In { get; init; }

    public required IConfiguration Configuration { get; init; }

    /// <summary>Creates the handler <c>status</c> uses to query readiness. Null uses a normal network handler.</summary>
    public Func<HttpMessageHandler>? HttpHandlerFactory { get; init; }

    /// <summary>Service overrides applied after the server composition, for example a test clock.</summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>Opens standard output for binary data, such as <c>backup create --output-file -</c>.</summary>
    public Func<Stream> StandardOutput { get; init; } = System.Console.OpenStandardOutput;

    public Stream OpenStandardOutput() => StandardOutput();

    /// <summary>The same environment with results and errors written to standard error, while standard output carries data.</summary>
    public CliEnvironment WithOutputToError() => new()
    {
        Out = Error,
        Error = Error,
        In = In,
        Configuration = Configuration,
        HttpHandlerFactory = HttpHandlerFactory,
        ConfigureServices = ConfigureServices,
        StandardOutput = StandardOutput,
    };

    public static CliEnvironment Console() => new()
    {
        Out = System.Console.Out,
        Error = System.Console.Error,
        In = System.Console.In,
        Configuration = new ConfigurationBuilder().AddEnvironmentVariables(MetashareOptions.EnvironmentPrefix).Build(),
    };
}

/// <summary>A failure that ends a command with a specific exit code and message.</summary>
public sealed class CliException(int exitCode, string code, string message, IReadOnlyList<FieldError>? fields = null) : Exception(message)
{
    public CliException()
        : this(ExitCodes.Failure, "failed", "The command failed.")
    {
    }

    public CliException(string message)
        : this(ExitCodes.Failure, "failed", message)
    {
    }

    public CliException(string message, Exception innerException)
        : this(ExitCodes.Failure, "failed", message) => _ = innerException;

    public int ExitCode { get; } = exitCode;

    public string Code { get; } = code;

    public IReadOnlyList<FieldError> Fields { get; } = fields ?? [];
}

/// <summary>Writes command results as text or JSON. JSON output never contains secrets.</summary>
public sealed class CliOutput(CliEnvironment environment, bool json)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public bool Json => json;

    public TextWriter Out => environment.Out;

    public TextWriter Error => environment.Error;

    public void Result(object jsonResult, string text)
    {
        if (json)
        {
            environment.Out.WriteLine(JsonSerializer.Serialize(jsonResult, JsonOptions));
        }
        else
        {
            environment.Out.WriteLine(text);
        }
    }

    public int Fail(CliException ex)
    {
        if (json)
        {
            environment.Out.WriteLine(JsonSerializer.Serialize(new
            {
                error = new { code = ex.Code, message = ex.Message, fields = ex.Fields.Count > 0 ? ex.Fields : null },
            }, JsonOptions));
        }
        else
        {
            environment.Error.WriteLine($"Error: {ex.Message}");
            foreach (var field in ex.Fields)
            {
                environment.Error.WriteLine($"  {field.Field}: {field.Message}");
            }
        }
        return ex.ExitCode;
    }
}

public static class CliInputs
{
    /// <summary>Reads a file, or standard input for <c>-</c>. Used for secrets and settings, never command arguments.</summary>
    public static string Read(string path, CliEnvironment environment, ref bool stdinUsed, string what)
    {
        if (path == "-")
        {
            if (stdinUsed)
            {
                throw new CliException(ExitCodes.InvalidInput, "invalid_input", "Only one input can come from standard input.");
            }
            stdinUsed = true;
            return environment.In.ReadToEnd();
        }
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.InvalidInput, "invalid_input", $"The {what} file cannot be read: {ex.Message}");
        }
    }

    public static string ReadSecret(string path, CliEnvironment environment, ref bool stdinUsed, string what) =>
        Read(path, environment, ref stdinUsed, what).TrimEnd('\r', '\n');
}

public static class CliDatabase
{
    /// <summary>Fails with <see cref="ExitCodes.NotReady"/> unless the database is reachable and fully migrated.</summary>
    public static async Task EnsureReadyAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        try
        {
            var pending = await services.GetRequiredService<MigrationRunner>().GetPendingAsync(MigrationPlanner.LoadEmbedded(), cancellationToken);
            if (pending.Count > 0)
            {
                throw new CliException(ExitCodes.NotReady, "starting",
                    "The share is still starting: the database schema is not current yet. Wait for the server to finish starting, then retry.");
            }
        }
        catch (NpgsqlException ex)
        {
            var cause = ex is PostgresException pg ? pg.MessageText : ex.Message;
            throw new CliException(ExitCodes.NotReady, "database_unavailable", $"The database is unavailable: {cause}");
        }
        catch (MigrationException ex)
        {
            throw new CliException(ExitCodes.Failure, "schema_mismatch", ex.Message);
        }
    }
}
