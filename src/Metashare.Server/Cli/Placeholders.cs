using System.CommandLine;

namespace Metashare.Server.Cli;

/// <summary>
/// Commands from the vision that later milestones implement. They parse their arguments now so the command surface is
/// stable, then exit with <see cref="ExitCodes.NotAvailable"/>.
/// </summary>
public static class Placeholders
{
    public static Command BackupCreate(CliEnvironment environment, Option<bool> json)
    {
        var command = new Command("create", "Create a backup of the share's database and logo in /data/backups.");
        command.Options.Add(new Option<string?>("--output-dir") { Description = "Directory for the backup file. Default: /data/backups." });
        return NotAvailable(command, "backup create", environment, json);
    }

    public static Command BackupVerify(CliEnvironment environment, Option<bool> json)
    {
        var command = new Command("verify", "Check a backup file's checksums and readability without changing the share.");
        command.Arguments.Add(new Argument<string>("file") { Description = "The backup file." });
        return NotAvailable(command, "backup verify", environment, json);
    }

    public static Command BackupRestore(CliEnvironment environment, Option<bool> json)
    {
        var command = new Command("restore", "Replace the entire share with the contents of a backup.");
        command.Arguments.Add(new Argument<string>("file") { Description = "The backup file." });
        command.Options.Add(new Option<bool>("--replace-existing") { Description = "Confirm replacing a share that is not empty." });
        command.Options.Add(new Option<bool>("--keep-api-keys") { Description = "Keep restored API keys, for a planned server move." });
        return NotAvailable(command, "backup restore", environment, json);
    }

    public static Command AdminRecover(CliEnvironment environment, Option<bool> json)
    {
        var command = new Command("recover", "Reset the password of an existing Administrator in an emergency.");
        command.Options.Add(new Option<string>("--username") { Description = "The Administrator's username.", Required = true });
        command.Options.Add(new Option<string?>("--password-file") { Description = "A file with the new password. Use - for standard input." });
        command.Options.Add(new Option<bool>("--reset-2fa") { Description = "Also invalidate the account's authenticator." });
        return NotAvailable(command, "admin recover", environment, json);
    }

    private static Command NotAvailable(Command command, string name, CliEnvironment environment, Option<bool> json)
    {
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), _ =>
            throw new CliException(ExitCodes.NotAvailable, "not_available",
                $"The command '{name}' is not available in this build yet.")));
        return command;
    }
}
