using System.CommandLine;
using Metashare.Server.Hosting;
using Microsoft.Extensions.Logging.Console;

namespace Metashare.Server.Cli;

/// <summary>
/// The eight operator commands from the vision, in the same binary as the server. Each supports <c>--help</c>,
/// <c>--json</c>, unattended use, and meaningful exit codes. Secrets are read only from files or standard input.
/// </summary>
public static class CliApp
{
    private static readonly HashSet<string> HelpAliases = new(StringComparer.Ordinal) { "-h", "--help", "-?", "/?", "/h", "--version" };

    /// <summary>
    /// Whether the arguments name a command. Host arguments such as <c>--environment=Development</c>, which test hosts
    /// pass, still start the server.
    /// </summary>
    public static bool IsCliInvocation(string[] args) =>
        args.Length > 0 && (!args[0].StartsWith('-') || HelpAliases.Contains(args[0]));

    public static async Task<int> RunAsync(string[] args, CliEnvironment environment, CancellationToken cancellationToken = default)
    {
        var root = BuildRootCommand(environment);
        var parse = root.Parse(args);
        if (parse.Errors.Count > 0)
        {
            foreach (var error in parse.Errors)
            {
                await environment.Error.WriteLineAsync($"Error: {error.Message}");
            }
            await environment.Error.WriteLineAsync("Run 'metashare --help' for usage.");
            return ExitCodes.InvalidInput;
        }
        return await parse.InvokeAsync(new InvocationConfiguration { Output = environment.Out, Error = environment.Error }, cancellationToken);
    }

    public static RootCommand BuildRootCommand(CliEnvironment environment)
    {
        var json = new Option<bool>("--json")
        {
            Description = "Write machine-readable JSON to standard output. JSON output never contains secrets.",
            Recursive = true,
        };
        var root = new RootCommand("pacanido Metashare. Without a command the server starts and serves HTTP.");
        root.Options.Add(json);

        var setup = new Command("setup", "Complete the initial setup of a new share.");
        setup.Subcommands.Add(SetupCommands.Code(environment, json));
        setup.Subcommands.Add(SetupCommands.Init(environment, json));
        root.Subcommands.Add(setup);

        root.Subcommands.Add(StatusCommands.Status(environment, json));
        root.Subcommands.Add(StatusCommands.Version(environment, json));

        var backup = new Command("backup",
            "Create, verify, and restore backups of the share's database and logo. A backup file contains the application keys, password "
            + "hashes, 2FA secrets, and email addresses: keep it as secret as the server itself.");
        backup.Subcommands.Add(BackupCommands.Create(environment, json));
        backup.Subcommands.Add(BackupCommands.Verify(environment, json));
        backup.Subcommands.Add(BackupCommands.Restore(environment, json));
        root.Subcommands.Add(backup);

        var admin = new Command("admin", "Emergency administration.");
        admin.Subcommands.Add(AdminCommands.Recover(environment, json));
        root.Subcommands.Add(admin);
        return root;
    }

    /// <summary>The application services for commands that use the database, built from the same composition as the server.</summary>
    internal static ServiceProvider BuildServices(CliEnvironment environment)
    {
        var services = new ServiceCollection();
        services.AddSingleton(environment.Configuration);
        services.AddLogging(logging =>
        {
            logging.AddSimpleConsole(o =>
            {
                o.SingleLine = true;
                o.ColorBehavior = LoggerColorBehavior.Disabled;
            });
            logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
            logging.SetMinimumLevel(LogLevel.Warning);
        });
        services.AddMetashareServices(environment.Configuration, FeatureModules.Discover([typeof(CliApp).Assembly]));
        environment.ConfigureServices?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>Runs a command body and turns failures into the exit code and output format.</summary>
    internal static async Task<int> RunCommandAsync(CliEnvironment environment, bool json, Func<CliOutput, Task<int>> body)
    {
        var output = new CliOutput(environment, json);
        try
        {
            return await body(output);
        }
        catch (CliException ex)
        {
            return output.Fail(ex);
        }
        catch (InvalidOperationException ex)
        {
            // Configuration problems such as an unreadable *_FILE variable.
            return output.Fail(new CliException(ExitCodes.Failure, "configuration_error", ex.Message));
        }
    }
}
