using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
using Metashare.Server.Cli;
using Microsoft.Extensions.Configuration;

namespace Metashare.Server.Tests;

public sealed class CliTests
{
    private sealed record Run(int ExitCode, string Out, string Error);

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private static async Task<Run> RunAsync(string[] args, Func<HttpMessageHandler>? http = null, params (string, string)[] config)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = new StringReader(""),
            Configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(config.Select(c => new KeyValuePair<string, string?>(c.Item1, c.Item2)))
                .Build(),
            HttpHandlerFactory = http,
        };
        var code = await CliApp.RunAsync(args, environment);
        return new Run(code, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--environment=Development" }, false)]
    [InlineData(new[] { "--applicationName=metashare", "--contentRoot=/app" }, false)]
    [InlineData(new[] { "status" }, true)]
    [InlineData(new[] { "--help" }, true)]
    [InlineData(new[] { "-h" }, true)]
    [InlineData(new[] { "--version" }, true)]
    public void Distinguishes_commands_from_host_arguments(string[] args, bool cli) =>
        Assert.Equal(cli, CliApp.IsCliInvocation(args));

    [Fact]
    public void Registers_exactly_the_eight_commands_of_the_vision()
    {
        var root = CliApp.BuildRootCommand(CliEnvironment.Console());
        static IEnumerable<string> Leaves(Command command, string prefix) =>
            command.Subcommands.Count == 0
                ? [prefix.Trim()]
                : command.Subcommands.SelectMany(c => Leaves(c, $"{prefix} {c.Name}"));
        Assert.Equal(
            ["admin recover", "backup create", "backup restore", "backup verify", "setup code", "setup init", "status", "version"],
            root.Subcommands.SelectMany(c => Leaves(c, c.Name)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Version_prints_the_version_alone()
    {
        var run = await RunAsync(["version"]);
        Assert.Equal(0, run.ExitCode);
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", run.Out.Trim());

        var json = await RunAsync(["version", "--json"]);
        Assert.Equal(run.Out.Trim(), JsonDocument.Parse(json.Out).RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Backup_verify_and_restore_check_the_file_before_needing_a_database()
    {
        var missing = await RunAsync(["backup", "verify", "/nonexistent/backup.zip", "--json"]);
        Assert.Equal(ExitCodes.InvalidInput, missing.ExitCode);
        Assert.Equal("file_unreadable", JsonDocument.Parse(missing.Out).RootElement.GetProperty("error").GetProperty("code").GetString());

        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "not a backup");
            foreach (var command in new[] { "verify", "restore" })
            {
                var run = await RunAsync(["backup", command, file, "--json"]);
                Assert.Equal(ExitCodes.BackupDamaged, run.ExitCode);
                Assert.Equal("backup_damaged", JsonDocument.Parse(run.Out).RootElement.GetProperty("error").GetProperty("code").GetString());
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Backup_create_takes_either_a_directory_or_a_file()
    {
        var run = await RunAsync(["backup", "create", "--output-dir", "/tmp", "--output-file", "/tmp/x.zip", "--json"]);
        Assert.Equal(ExitCodes.InvalidInput, run.ExitCode);
    }

    [Fact]
    public void Backup_help_says_the_file_is_a_secret()
    {
        var root = CliApp.BuildRootCommand(CliEnvironment.Console());
        var backup = root.Subcommands.Single(c => c.Name == "backup");
        Assert.Contains("secret", backup.Description, StringComparison.Ordinal);
        Assert.Contains("secret", backup.Subcommands.Single(c => c.Name == "create").Description, StringComparison.Ordinal);
        Assert.Contains("--keep-api-keys", backup.Subcommands.Single(c => c.Name == "restore").Options.Select(o => o.Name));
    }

    [Fact]
    public async Task Unknown_commands_and_missing_arguments_are_usage_errors()
    {
        Assert.Equal(ExitCodes.InvalidInput, (await RunAsync(["bogus"])).ExitCode);
        Assert.Equal(ExitCodes.InvalidInput, (await RunAsync(["backup", "verify"])).ExitCode);
        Assert.Equal(ExitCodes.InvalidInput, (await RunAsync(["setup", "init", "--setup-code", "inline-secret"])).ExitCode);
        // The new password of an emergency recovery is accepted only from a file or standard input.
        Assert.Equal(ExitCodes.InvalidInput, (await RunAsync(["admin", "recover", "--username", "founder"])).ExitCode);
        Assert.Equal(ExitCodes.InvalidInput, (await RunAsync(["admin", "recover", "--username", "founder", "--password", "inline-secret"])).ExitCode);
    }

    [Fact]
    public async Task Setup_code_never_puts_the_code_in_json()
    {
        var run = await RunAsync(["setup", "code", "--json"]);
        Assert.Equal(ExitCodes.InvalidInput, run.ExitCode);
        Assert.Equal("output_file_required", JsonDocument.Parse(run.Out).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Setup_init_requires_a_code_before_touching_the_database()
    {
        var run = await RunAsync(["setup", "init", "--share-name", "Archive", "--json"]);
        Assert.Equal(ExitCodes.InvalidInput, run.ExitCode);
        Assert.Equal("setup_code_required", JsonDocument.Parse(run.Out).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Status_reports_starting_when_the_server_does_not_answer()
    {
        var run = await RunAsync(["status", "--json"], config: ("STATUS_URL", "http://127.0.0.1:9/readyz"));
        Assert.Equal(ExitCodes.NotReady, run.ExitCode);
        Assert.Equal("starting", JsonDocument.Parse(run.Out).RootElement.GetProperty("state").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"status":"ready","setup":"pending","version":"x"}""", ExitCodes.AwaitingSetup, "awaiting_setup")]
    [InlineData(HttpStatusCode.OK, """{"status":"ready","setup":"complete","version":"x"}""", ExitCodes.Success, "ready")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"status":"starting","version":"x"}""", ExitCodes.NotReady, "starting")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"status":"unavailable","version":"x"}""", ExitCodes.NotReady, "unavailable")]
    public async Task Status_distinguishes_starting_awaiting_setup_and_ready(HttpStatusCode status, string body, int exitCode, string state)
    {
        var run = await RunAsync(["status", "--json"], () => new StubHandler(status, body));
        Assert.Equal(exitCode, run.ExitCode);
        Assert.Equal(state, JsonDocument.Parse(run.Out).RootElement.GetProperty("state").GetString());
    }
}
