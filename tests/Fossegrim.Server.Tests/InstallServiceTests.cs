using System.Net;
using Fossegrim.Server.Installation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fossegrim.Server.Tests;

/// <summary>
/// install-service against an operating system that only records what it is asked to do.
/// Starting the service starts the server in memory on the same data directory.
/// </summary>
public sealed class InstallServiceTests : ServerTest
{
	private const string UnitFile = "/etc/systemd/system/fossegrim.service";

	private readonly FakeOperatingSystem system = new() { IsRoot = true };

	/// <summary>The server that runs as the service, if it runs.</summary>
	private InMemoryServer? service;

	private bool userExists;

	public InstallServiceTests()
	{
		// install-service is what gives the password; the service itself has nobody to show it to.
		system.Answer = line => line switch
		{
			"id -u fossegrim" => userExists ? new CommandResult(0, "973") : new CommandResult(1, "id: 'fossegrim': no such user"),
			"systemctl is-active --quiet fossegrim.service" => new CommandResult(service is null ? 3 : 0, ""),
			_ => null,
		};
		system.OnCommand = line =>
		{
			switch (line)
			{
			case "systemctl start fossegrim.service":
				service = StartServer();
				break;
			case "systemctl stop fossegrim.service":
				service?.Dispose();
				service = null;
				break;
			}
			if (line.StartsWith("useradd ", StringComparison.Ordinal))
				userExists = true;
		};
	}

	[Fact]
	public async Task TellsWhereTheWebInterfaceIs()
	{
		var run = await Install();

		Assert.Equal(0, run.ExitCode);
		Assert.Matches(@"Web interface: http://\S+:5480/", run.Output);
	}

	[Theory]
	[InlineData("http://10.0.0.5:8080/", "--listen", "10.0.0.5:8080")]
	[InlineData("https://127.0.0.1:443/", "--listen", "127.0.0.1:443", "--https")]
	public async Task TellsTheAddressItWasGiven(string url, params string[] options)
	{
		var run = await Install(options: options);

		Assert.Contains($"Web interface: {url}", run.Output);
		Assert.Contains($" {string.Join(' ', options)}\n", system.Files[UnitFile]);
	}

	/// <summary>Otherwise the running service would be stopped, and the new one would not start.</summary>
	[Fact]
	public async Task CertificateThatCannotBeUsedIsFoundBeforeAnythingChanges()
	{
		var run = await Install(options: ["--certificate", "/nowhere/fullchain.pem", "--certificate-key", "/nowhere/privkey.pem"]);

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("/nowhere/fullchain.pem", run.Error);
		Assert.Empty(system.Commands);
	}

	[Fact]
	public async Task CreatesAServiceUserAndStartsTheServiceWithAutostart()
	{
		await Install();

		Assert.Equal(
		[
			"id -u fossegrim",
			$"useradd --system --user-group --no-create-home --home-dir {DataDirectory} --shell /usr/sbin/nologin fossegrim",
			"systemctl is-active --quiet fossegrim.service",
			$"install -d -m 700 -o fossegrim -g fossegrim {DataDirectory}",
			"systemctl daemon-reload",
			"systemctl enable fossegrim.service",
			"systemctl start fossegrim.service",
		], system.Commands);
		Assert.Equal([("/home/admin/Downloads/fossegrim-server", "/opt/fossegrim/fossegrim-server")], system.Copies);
		Assert.Equal("/opt/fossegrim/fossegrim-server", system.Links["/usr/local/bin/fossegrim-server"]);
		var unit = system.Files[UnitFile];
		Assert.Contains($"ExecStart=/opt/fossegrim/fossegrim-server --data-dir {DataDirectory}\n", unit);
		Assert.Contains("\nUser=fossegrim\n", unit);
		Assert.Contains($"\nReadWritePaths={DataDirectory}\n", unit);
		Assert.Contains("\nWantedBy=multi-user.target\n", unit);
	}

	[Fact]
	public async Task RunningAgainKeepsUserDataAndPasswordAndRestartsTheService()
	{
		await Install();
		service!.SetPassword("correct horse battery");
		var commandsBefore = system.Commands.Count;

		var second = await Install();

		Assert.Equal(0, second.ExitCode);
		Assert.Equal(
		[
			"id -u fossegrim",
			"systemctl is-active --quiet fossegrim.service",
			"systemctl stop fossegrim.service",
			$"install -d -m 700 -o fossegrim -g fossegrim {DataDirectory}",
			"systemctl daemon-reload",
			"systemctl enable fossegrim.service",
			"systemctl start fossegrim.service",
		], system.Commands.Skip(commandsBefore));
		Assert.Contains("password is the same", second.Output);
		using var response = await InMemoryServer.SignIn(service!.CreatePageClient(), "correct horse battery");
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
	}

	[Fact]
	public async Task QuotesTheDataDirectoryForSystemd()
	{
		var directory = Path.Combine(DataDirectory, "my data 100%");
		ServiceDoesNotStart();

		await Install(directory);

		var unit = system.Files[UnitFile];
		Assert.Contains($"ExecStart=/opt/fossegrim/fossegrim-server --data-dir \"{directory.Replace("%", "%%")}\"\n", unit);
		Assert.Contains($"ReadWritePaths=\"{directory.Replace("%", "%%")}\"", unit);
	}

	[Fact]
	public async Task NeedsRoot()
	{
		system.IsRoot = false;

		var run = await Install();

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("sudo", run.Error);
		Assert.Empty(system.Commands);
	}

	[Fact]
	public async Task NeedsTheProgramAsOneFile()
	{
		system.ProgramFile = null;

		var run = await Install();

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("single file", run.Error);
	}

	[Fact]
	public async Task RefusesAServiceUserThatIsRoot()
	{
		var answer = system.Answer;
		system.Answer = line => line == "id -u fossegrim" ? new CommandResult(0, "0\n") : answer(line);

		var run = await Install();

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("does not run as root", run.Error);
		Assert.Equal(["id -u fossegrim"], system.Commands);
	}

	[Fact]
	public async Task StopsWhenACommandFails()
	{
		var answer = system.Answer;
		system.Answer = line => line.StartsWith("useradd ", StringComparison.Ordinal)
			? new CommandResult(9, "useradd: group fossegrim exists")
			: answer(line);

		var run = await Install();

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("useradd: group fossegrim exists", run.Error);
		Assert.DoesNotContain(system.Commands, line => line.StartsWith("systemctl", StringComparison.Ordinal));
	}

	[Fact]
	public async Task NamesTheLogWhenTheServiceDoesNotStart()
	{
		ServiceDoesNotStart();

		var run = await Install();

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("journalctl -u fossegrim.service", run.Error);
	}

	[Fact]
	public async Task DoesNotCopyTheProgramOntoItself()
	{
		system.ProgramFile = "/opt/fossegrim/fossegrim-server";

		var run = await Install();

		Assert.Equal(0, run.ExitCode);
		Assert.Empty(system.Copies);
	}

	private void ServiceDoesNotStart()
	{
		var answer = system.Answer;
		system.OnCommand = _ => { };
		system.Answer = line => line == "systemctl start fossegrim.service" ? new CommandResult(1, "Job failed") : answer(line);
	}

	private Task<CommandRun> Install(string? dataDirectory = null, params string[] options) => CommandRun.Start(
		["install-service", "--data-dir", dataDirectory ?? DataDirectory, .. options],
		Clock,
		services => services.Replace(ServiceDescriptor.Singleton<IOperatingSystem>(system)));
}
