using Fossegrim.Core.Logins;
using Fossegrim.Server.Configuration;
using Fossegrim.Server.Networking;

namespace Fossegrim.Server.Installation;

/// <summary>
/// install-service: the server as a systemd service that starts with the system and runs as a user of its own without any
/// rights. Running it again updates the service and keeps the data.
/// </summary>
internal sealed class ServiceInstaller(
	IOperatingSystem system, ServerOptions options, WebAddress address, LoginService logins, ConsoleOutput console)
{
	public const string ProgramFile = "/opt/fossegrim/fossegrim-server";
	public const string Command = "/usr/local/bin/fossegrim-server";

	private const string User = SystemdUnit.User;
	private const string Unit = SystemdUnit.Name;

	public void Install()
	{
		if (!system.IsRoot)
			throw new CommandException("install-service needs root once. Run it with sudo.");
		var program = system.ProgramFile
			?? throw new CommandException("install-service needs the release build of fossegrim-server, which is a single file.");
		// Also finds out whether a given certificate can be used, before anything changes.
		var url = address.Url();

		EnsureUser();
		if (system.Run("systemctl", "is-active", "--quiet", Unit).Succeeded)
			system.Require("systemctl", "stop", Unit);
		if (program != ProgramFile)
			system.CopyProgram(program, ProgramFile);
		system.Link(Command, ProgramFile);
		if (!SystemdUnit.CreatesDataDirectory(options.DataDirectory))
			system.Require("install", "-d", "-m", "700", "-o", User, "-g", User, options.DataDirectory);
		system.WriteFile(SystemdUnit.FilePath, SystemdUnit.Text(new ServiceDefinition(ProgramFile, options)));
		system.Require("systemctl", "daemon-reload");
		system.Require("systemctl", "enable", Unit);
		// Returns once the server says that it is ready, so its database exists from here on.
		if (!system.Run("systemctl", "start", Unit).Succeeded)
			throw new CommandException($"The service does not start. Its log says why: journalctl -u {Unit}");

		console.WriteLine("Fossegrim runs as a service now and starts with the system.");
		console.WriteLine($"Web interface: {url}");
		console.WriteLine($"Name:          {logins.NameOf(AccountRole.Admin)}");
		console.WriteLine(logins.HasPassword(AccountRole.Admin)
			? "The password is the same as before. A new one: sudo fossegrim-server set-password"
			: $"Password:      {logins.SetRandomPassword(AccountRole.Admin)}   It is shown only this once; change it in the settings.");
	}

	/// <summary>A user that may do nothing but run the server. An existing one is used again, unless it is root.</summary>
	private void EnsureUser()
	{
		var existing = system.Run("id", "-u", User);
		if (existing.Succeeded)
		{
			if (existing.Output.Trim() == "0")
				throw new CommandException($"The user {User} is root. Fossegrim does not run as root.");
			return;
		}
		system.Require("useradd", "--system", "--user-group", "--no-create-home", "--home-dir", options.DataDirectory,
			"--shell", "/usr/sbin/nologin", User);
	}
}
