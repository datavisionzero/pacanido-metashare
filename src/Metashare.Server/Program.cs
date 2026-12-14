using Metashare.Server.Cli;
using Metashare.Server.Hosting;

namespace Metashare.Server;

/// <summary>
/// The single server binary. Without a command it serves HTTP; with one of the eight CLI commands it runs that command.
/// </summary>
public sealed class Program
{
    private Program()
    {
    }

    public static async Task<int> Main(string[] args)
    {
        if (CliApp.IsCliInvocation(args))
        {
            return await CliApp.RunAsync(args, CliEnvironment.Console());
        }

        WebApplication app;
        try
        {
            app = MetashareHost.Build(MetashareHost.CreateBuilder(args));
            // Read the configuration now, so an invalid value such as a weak setup code stops the process before startup.
            _ = app.Services.GetRequiredService<MetashareOptions>();
        }
        catch (InvalidOperationException ex)
        {
            await Console.Error.WriteLineAsync($"Metashare cannot start: {ex.Message}");
            return 1;
        }
        try
        {
            await app.RunAsync();
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Startup failures such as a failed migration end here. The message names the cause without credentials.
            app.Logger.LogCritical("Metashare stopped: {Reason}", ex.Message);
            return 1;
        }
    }
}
