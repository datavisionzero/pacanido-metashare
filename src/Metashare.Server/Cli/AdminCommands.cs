using System.CommandLine;
using Metashare.Core.Errors;
using Metashare.Server.Features.Members;
using Metashare.Server.Features.Setup;

namespace Metashare.Server.Cli;

/// <summary><c>admin recover</c>: emergency recovery of an existing Administrator account.</summary>
public static class AdminCommands
{
    public static Command Recover(CliEnvironment environment, Option<bool> json)
    {
        var username = new Option<string>("--username") { Description = "The existing Administrator's username.", Required = true };
        var passwordFile = new Option<string>("--password-file")
        {
            Description = "A file containing the new password. Use - for standard input. The password is never accepted as an argument.",
            Required = true,
        };
        var resetTwoFactor = new Option<bool>("--reset-2fa")
        {
            Description = "Also invalidate the account's authenticator. The Administrator must then enroll a new one at the next sign-in, "
                + "even if the share makes two-factor authentication optional. Without this option the authenticator stays.",
        };
        var command = new Command("recover",
            "Reset the password of an existing Administrator in an emergency, even if the share has only one Administrator and all "
            + "recovery codes are lost. Ends every session of the account and invalidates its password recovery codes and 2FA backup "
            + "codes. Writes an audit entry naming the server console and notifies every other Administrator. It cannot create an "
            + "account, grant a role, or reopen setup.");
        command.Options.Add(username);
        command.Options.Add(passwordFile);
        command.Options.Add(resetTwoFactor);
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), async output =>
        {
            var stdinUsed = false;
            var password = CliInputs.ReadSecret(parse.GetValue(passwordFile)!, environment, ref stdinUsed, "password");
            await using var services = CliApp.BuildServices(environment);
            await CliDatabase.EnsureReadyAsync(services, ct);
            await using var scope = services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<SetupService>().GetStatusAsync(ct) != SetupStatus.Complete)
            {
                throw new CliException(ExitCodes.AwaitingSetup, "setup_pending",
                    "Initial setup is not complete, so there is no Administrator to recover. Complete setup instead.");
            }

            AdministratorRecoveryResult result;
            try
            {
                result = await scope.ServiceProvider.GetRequiredService<AdministratorRecovery>()
                    .RecoverAsync(parse.GetValue(username), password, parse.GetValue(resetTwoFactor), ct);
            }
            catch (MetashareException ex)
            {
                throw new CliException(ex.Kind == ErrorKind.Validation ? ExitCodes.InvalidInput : ExitCodes.Failure, ex.Code, ex.Message, ex.Fields);
            }

            var twoFactor = result.TwoFactorReset
                ? "Two-factor authentication was reset: a new authenticator must be enrolled at the next sign-in."
                : "Two-factor authentication was left unchanged.";
            output.Result(
                new
                {
                    recovered = true,
                    username = result.Username,
                    sessionsEnded = result.SessionsEnded,
                    twoFactorReset = result.TwoFactorReset,
                    administratorsNotified = result.AdministratorsNotified,
                },
                $"The password of Administrator '{result.Username}' was reset. {result.SessionsEnded} session(s) ended; recovery codes and "
                + $"backup codes no longer work. {twoFactor} {result.AdministratorsNotified} other Administrator(s) notified.");
            return ExitCodes.Success;
        }));
        return command;
    }
}
