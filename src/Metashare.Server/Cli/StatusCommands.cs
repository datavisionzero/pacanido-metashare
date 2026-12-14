using System.CommandLine;
using Metashare.Server.Features.Health;
using Metashare.Server.Hosting;

namespace Metashare.Server.Cli;

/// <summary><c>status</c> and <c>version</c>.</summary>
public static class StatusCommands
{
    public static Command Status(CliEnvironment environment, Option<bool> json)
    {
        var command = new Command("status",
            "Report whether the server is starting, awaiting setup, or ready for sign-in. Exit codes: 0 ready, "
            + "6 awaiting setup, 4 starting or unavailable.");
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), async output =>
        {
            var options = MetashareOptions.Load(environment.Configuration);
            var readiness = await QueryAsync(environment, options.StatusUrl, ct);
            var version = MetashareVersion.Current;
            switch (readiness)
            {
                case { Status: "ready", Setup: "complete" }:
                    output.Result(new { state = "ready", setup = "complete", version },
                        $"Metashare {version} is ready for sign-in at {options.PublicUrl}.");
                    return ExitCodes.Success;
                case { Status: "ready" }:
                    output.Result(new { state = "awaiting_setup", setup = "pending", version },
                        $"Metashare {version} is awaiting setup. Run 'metashare setup code' for the code, then complete "
                        + "setup in the web app or with 'metashare setup init'.");
                    return ExitCodes.AwaitingSetup;
                case { Status: "unavailable" }:
                    output.Result(new { state = "unavailable", version },
                        $"Metashare {version} is running but cannot reach its database.");
                    return ExitCodes.NotReady;
                default:
                    output.Result(new { state = "starting", version },
                        "Metashare is starting or not running: the server does not report readiness yet.");
                    return ExitCodes.NotReady;
            }
        }));
        return command;
    }

    public static Command Version(CliEnvironment environment, Option<bool> json)
    {
        var command = new Command("version", "Show the installed Metashare version.");
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), output =>
        {
            output.Result(new { version = MetashareVersion.Current }, MetashareVersion.Current);
            return Task.FromResult(ExitCodes.Success);
        }));
        return command;
    }

    private static async Task<ReadinessView?> QueryAsync(CliEnvironment environment, Uri url, CancellationToken cancellationToken)
    {
        using var client = environment.HttpHandlerFactory is { } factory ? new HttpClient(factory()) : new HttpClient();
        client.Timeout = TimeSpan.FromSeconds(5);
        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            return await response.Content.ReadFromJsonAsync<ReadinessView>(CliOutput.JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
