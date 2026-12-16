using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metashare.Core.Errors;
using Metashare.Core.Setup;
using Metashare.Server.Features.Audit;
using Metashare.Server.Features.Setup;
using Metashare.Server.Hosting;

namespace Metashare.Server.Cli;

/// <summary><c>setup code</c> and <c>setup init</c>.</summary>
public static class SetupCommands
{
    public static Command Code(CliEnvironment environment, Option<bool> json)
    {
        var outputFile = new Option<string?>("--output-file")
        {
            Description = "Write the code to this file (created with owner-only permissions) instead of standard output.",
        };
        var command = new Command("code",
            "Show the generated one-time setup code while initial setup is pending. Prints only the code, so it can be "
            + "captured by a script. A code supplied through the deployment configuration is never shown.");
        command.Options.Add(outputFile);
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), async output =>
        {
            var file = parse.GetValue(outputFile);
            if (output.Json && file is null)
            {
                throw new CliException(ExitCodes.InvalidInput, "output_file_required",
                    "JSON output never contains the setup code. Add --output-file to receive it.");
            }
            await using var services = CliApp.BuildServices(environment);
            await CliDatabase.EnsureReadyAsync(services, ct);
            await using var scope = services.CreateAsyncScope();
            var info = await scope.ServiceProvider.GetRequiredService<SetupService>().RevealCodeAsync(ct);

            if (info.Status == SetupStatus.Complete)
            {
                throw new CliException(ExitCodes.SetupAlreadyComplete, "setup_complete",
                    "Setup is already complete. The setup code is no longer valid.");
            }
            if (info.Source == SetupCodeSource.Configured)
            {
                throw new CliException(ExitCodes.SetupCodeRejected, "configured_code",
                    $"The setup code comes from the deployment configuration ({MetashareOptions.EnvironmentPrefix}SETUP_CODE or {MetashareOptions.EnvironmentPrefix}SETUP_CODE_FILE) and is not shown.");
            }
            if (info.GeneratedCode is not { } code)
            {
                throw new CliException(ExitCodes.NotReady, "code_not_generated",
                    "No setup code exists yet. Start the server once so it generates one, then retry.");
            }
            if (file is not null)
            {
                WriteOwnerOnly(file, code + "\n");
                output.Result(new { setup = "pending", codeSource = SetupCodeSource.Generated, outputFile = file },
                    $"The setup code was written to {file}.");
            }
            else
            {
                output.Out.WriteLine(code);
            }
            return ExitCodes.Success;
        }));
        return command;
    }

    public static Command Init(CliEnvironment environment, Option<bool> json)
    {
        var input = new Option<string?>("--input")
        {
            Description = "A JSON file with the same fields as the web wizard: setupCode, shareName, administrator "
                + "{ username, password, email }, settings { registration, defaultRole, emailPolicy, invitationValidityDays, "
                + "smtp { host, port, security, username, password, senderAddress }, minimumConfirmations, auditRetentionDays, "
                + "artworkEnabled, directPublication, automaticApprovalEnabled, automaticApprovalHours, "
                + "automaticApprovalWithPotentialDuplicates, correctionReminderHours, correctionCloseHours, "
                + "dailyApiLimits { reader, contributor, trusted_contributor, moderator, administrator } }. "
                + "Use - for standard input.",
        };
        var codeFile = new Option<string?>("--setup-code-file") { Description = "A file containing the setup code. Use - for standard input." };
        var shareName = new Option<string?>("--share-name") { Description = "The share's name, 1 to 100 characters." };
        var username = new Option<string?>("--admin-username") { Description = "The first Administrator's username." };
        var email = new Option<string?>("--admin-email") { Description = "The first Administrator's email address (optional)." };
        var passwordFile = new Option<string?>("--admin-password-file") { Description = "A file containing the Administrator's password. Use - for standard input." };
        var registration = new Option<string?>("--registration") { Description = "Registration mode: invitation (default) or open." };
        var defaultRole = new Option<string?>("--default-role") { Description = "Role of members who join without an invitation: reader (default) or contributor." };
        var emailPolicy = new Option<string?>("--email-policy")
        {
            Description = "Email policy: disabled, optional (default), or required. Required needs SMTP settings in the input file "
                + "and the Administrator's address; setup sends a test message to it.",
        };
        var smtpPasswordFile = new Option<string?>("--smtp-password-file")
        {
            Description = "A file containing the SMTP password, added to the input file's smtp settings. Use - for standard input.",
        };

        var command = new Command("init",
            "Complete initial setup with the setup code and the supplied settings, using the same rules and defaults as "
            + "the web wizard. An existing share is left unchanged (exit code 3). Secrets are read only from files or "
            + "standard input.");
        foreach (var option in new Option[] { input, codeFile, shareName, username, email, passwordFile, registration, defaultRole, emailPolicy, smtpPasswordFile })
        {
            command.Options.Add(option);
        }
        command.SetAction((parse, ct) => CliApp.RunCommandAsync(environment, parse.GetValue(json), async output =>
        {
            var stdinUsed = false;
            var request = new SetupRequest();
            if (parse.GetValue(input) is { } inputPath)
            {
                var text = CliInputs.Read(inputPath, environment, ref stdinUsed, "input");
                try
                {
                    request = JsonSerializer.Deserialize<SetupRequest>(text, CliOutput.JsonOptions) ?? request;
                }
                catch (JsonException)
                {
                    throw new CliException(ExitCodes.InvalidInput, "invalid_input", "The input file is not valid JSON in the setup format.");
                }
            }
            var admin = request.Administrator ?? new SetupAdministrator();
            if (parse.GetValue(codeFile) is { } codePath)
            {
                request = request with { SetupCode = CliInputs.ReadSecret(codePath, environment, ref stdinUsed, "setup code") };
            }
            if (parse.GetValue(passwordFile) is { } passwordPath)
            {
                admin = admin with { Password = CliInputs.ReadSecret(passwordPath, environment, ref stdinUsed, "password") };
            }
            admin = admin with
            {
                Username = parse.GetValue(username) ?? admin.Username,
                Email = parse.GetValue(email) ?? admin.Email,
            };
            var settings = request.Settings ?? [];
            if (parse.GetValue(registration) is { } mode)
            {
                settings["registration"] = mode;
            }
            if (parse.GetValue(emailPolicy) is { } policy)
            {
                settings["emailPolicy"] = policy;
            }
            if (parse.GetValue(defaultRole) is { } role)
            {
                settings["defaultRole"] = role;
            }
            if (parse.GetValue(smtpPasswordFile) is { } smtpPasswordPath)
            {
                var smtpPassword = CliInputs.ReadSecret(smtpPasswordPath, environment, ref stdinUsed, "SMTP password");
                var smtp = settings["smtp"] as JsonObject;
                if (smtp is null)
                {
                    throw new CliException(ExitCodes.InvalidInput, "smtp_required",
                        "Describe the SMTP server in the input file's settings.smtp before adding its password.");
                }
                smtp["password"] = smtpPassword;
            }
            request = request with
            {
                ShareName = parse.GetValue(shareName) ?? request.ShareName,
                Administrator = admin,
                Settings = settings.Count > 0 ? settings : null,
            };
            if (string.IsNullOrWhiteSpace(request.SetupCode))
            {
                throw new CliException(ExitCodes.InvalidInput, "setup_code_required",
                    "Supply the setup code with --setup-code-file or in the input file.");
            }

            await using var services = CliApp.BuildServices(environment);
            await CliDatabase.EnsureReadyAsync(services, ct);
            await using var scope = services.CreateAsyncScope();
            var options = services.GetRequiredService<MetashareOptions>();
            try
            {
                var completed = await scope.ServiceProvider.GetRequiredService<SetupService>().CompleteAsync(request, AuditSources.Cli, ct);
                var text = $"Setup is complete. Sign in at {options.PublicUrl} as {completed.AdministratorUsername}.";
                foreach (var warning in completed.Warnings)
                {
                    text += $"{Environment.NewLine}Recommendation: {warning.Message}";
                }
                output.Result(
                    new
                    {
                        result = "configured",
                        shareName = completed.ShareName,
                        administrator = completed.AdministratorUsername,
                        signInUrl = options.PublicUrl.ToString(),
                        warnings = completed.Warnings.Select(w => new { code = w.Code, message = w.Message, keys = w.Keys }),
                    },
                    text);
                return ExitCodes.Success;
            }
            catch (MetashareException ex)
            {
                throw ex.Code switch
                {
                    "setup_complete" => new CliException(ExitCodes.SetupAlreadyComplete, ex.Code,
                        "This share is already set up. Nothing was changed."),
                    "invalid_setup_code" => new CliException(ExitCodes.SetupCodeRejected, ex.Code, ex.Message),
                    _ when ex.Kind == ErrorKind.Validation => new CliException(ExitCodes.InvalidInput, ex.Code,
                        "Some setup values need attention.", ex.Fields),
                    _ => new CliException(ExitCodes.Failure, ex.Code, ex.Message),
                };
            }
        }));
        return command;
    }

    private static void WriteOwnerOnly(string path, string content)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream);
        writer.Write(content);
    }
}
