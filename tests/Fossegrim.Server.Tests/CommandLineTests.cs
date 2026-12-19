using System.Net;
using Fossegrim.Server.Configuration;

namespace Fossegrim.Server.Tests;

public sealed class CommandLineTests : ServerTest
{
	[Theory]
	[InlineData("--data-dri", "/tmp/x")]
	[InlineData("pair")]
	[InlineData("--data-dri=/tmp/x")]
	[InlineData("--https=true")]
	[InlineData("set-password", "secret-password")]
	[InlineData("--operator")]
	[InlineData("--urls=http://0.0.0.0:0")]
	[InlineData("--data-dir")]
	[InlineData("--data-dir=")]
	[InlineData("set-password", "--data-dir", "--https")]
	public async Task UnknownOrIncompleteArgumentsAreRefused(params string[] args)
	{
		// Never the default data directory, should the arguments be accepted after all.
		string[] withDataDirectory = args is ["set-password", ..]
			? ["set-password", "--data-dir", DataDirectory, .. args[1..]]
			: ["--data-dir", DataDirectory, .. args];

		var run = await CommandRun.Start(withDataDirectory, Clock);

		Assert.Equal(2, run.ExitCode);
		Assert.Contains("fossegrim-server set-password", run.Error);
	}

	[Theory]
	[InlineData("--help")]
	[InlineData("install-service", "--help")]
	public async Task HelpPrintsUsage(params string[] args)
	{
		var run = await CommandRun.Start(args, Clock);

		Assert.Equal(0, run.ExitCode);
		Assert.Contains("--data-dir", run.Output);
		Assert.Contains("fossegrim-server install-service", run.Output);
	}

	[Fact]
	public async Task VersionIsPrinted()
	{
		var run = await CommandRun.Start(["--version"], Clock);

		Assert.Equal(0, run.ExitCode);
		Assert.Equal(ServerVersion.Text, run.Output.Trim());
	}

	[Theory]
	[InlineData(true, true, "install-service")]
	[InlineData(true, false, "install-service")]
	[InlineData(true, true, "set-password")]
	[InlineData(false, false, "set-password")]
	[InlineData(false, true, "set-password", "--data-dir", "/srv/music")]
	public void CommandsForTheServiceUseItsData(bool expected, bool isRoot, params string[] args)
	{
		Assert.True(CommandLine.TryParse(args, isRoot, out var commandLine, out _));

		Assert.Equal(expected, commandLine.ConfigurationArguments.Contains("--Fossegrim:DataDir=/var/lib/fossegrim"));
	}

	[Fact]
	public async Task SetPasswordTakesWhatIsPipedIntoIt()
	{
		var server = StartServer();
		using var signedInBefore = server.CreateSignedInClient();

		var run = await CommandRun.Start(["set-password", "--data-dir", DataDirectory], Clock, input: "correct horse battery\n");

		Assert.Equal(0, run.ExitCode);
		Assert.DoesNotContain("correct horse", run.Output, StringComparison.Ordinal);
		using var response = await InMemoryServer.SignIn(server.CreatePageClient(), "correct horse battery");
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		using var ended = await signedInBefore.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
	}

	[Fact]
	public async Task SetPasswordWithNothingGivesARandomOne()
	{
		var server = StartServer();

		var run = await CommandRun.Start(["set-password", "--data-dir", DataDirectory], Clock);

		Assert.Equal(0, run.ExitCode);
		using var response = await InMemoryServer.SignIn(server.CreatePageClient(), FirstStartTests.PasswordIn(run.Output));
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
	}

	[Fact]
	public async Task SetPasswordRefusesAShortOne()
	{
		StartServer();

		var run = await CommandRun.Start(["set-password", "--data-dir", DataDirectory], Clock, input: "1234567\n");

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("8 to 256 characters", run.Error);
	}

	[Fact]
	public async Task SetPasswordWithoutServerDataFailsAndCreatesNothing()
	{
		var run = await CommandRun.Start(["set-password", "--data-dir", DataDirectory], Clock);

		Assert.Equal(1, run.ExitCode);
		Assert.Contains(DataDirectory, run.Error);
		Assert.False(Directory.Exists(DataDirectory));
	}

	[Fact]
	public async Task ServerRunsWithTheGivenDataDirectory()
	{
		var run = await CommandRun.Start(["--data-dir", DataDirectory, "--listen", "127.0.0.1:0"], Clock);

		Assert.Equal(0, run.ExitCode);
		Assert.True(File.Exists(Path.Combine(DataDirectory, "fossegrim.db")));
		Assert.Contains("http://127.0.0.1:", run.Output);
	}
}
