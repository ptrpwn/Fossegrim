using System.Diagnostics.CodeAnalysis;
using Fossegrim.Core.Logins;

namespace Fossegrim.Server.Configuration;

internal enum ServerCommand
{
	Run,
	SetPassword,
	InstallService,
	Help,
	Version,
}

/// <summary>
/// The command line in Fossegrim's own form, translated for .NET's configuration.
/// Unknown arguments are refused, because .NET's configuration would silently ignore them.
/// </summary>
internal sealed record CommandLine(ServerCommand Command, string[] ConfigurationArguments)
{
	/// <summary>Whether anything but the command was given.</summary>
	public bool HasOptions { get; private init; }

	/// <summary>Whose password set-password sets.</summary>
	public AccountRole Account { get; private init; } = AccountRole.Admin;

	public const string Usage = """
		Usage:
		  fossegrim-server [options]                  Start the server
		  fossegrim-server install-service [options]  Install the server as a systemd service, or update it, and start
		                                              it. An update without options keeps those from before. Needs root
		  fossegrim-server set-password [options]     Set the password of the web interface: that of the admin, or with
		                                              --operator that of the operator

		Options:
		  --data-dir <path>       Directory for everything the server keeps. For a service, and for root,
		                          /var/lib/fossegrim unless set otherwise
		  --listen <address:port> Where the web interface can be reached (default: port 5480 on all addresses of
		                          the machine). Example for this machine alone: 127.0.0.1:5480
		  --https                 Serve the web interface with HTTPS and a certificate of its own. Browsers warn
		                          about it once, because nobody vouches for it
		  --certificate <file>    Serve it with HTTPS and this certificate, for example fullchain.pem of certbot. A
		                          renewed one is taken over without a restart
		  --certificate-key <file>
		                          The private key of that certificate, for example privkey.pem
		  --version               Show the version
		  --help                  Show this text

		Settings of .NET's configuration can be given as --Section:Key=value.
		""";

	/// <param name="isRoot">Root runs commands for the service, so its data directory is the default.</param>
	public static bool TryParse(string[] args, bool isRoot, [NotNullWhen(true)] out CommandLine? result,
		[NotNullWhen(false)] out string? error)
	{
		var command = args switch
		{
			["set-password", ..] => ServerCommand.SetPassword,
			["install-service", ..] => ServerCommand.InstallService,
			_ => ServerCommand.Run,
		};
		var configuration = new List<string>();
		var account = AccountRole.Admin;
		result = null;

		var remaining = new Queue<string>(command == ServerCommand.Run ? args : args[1..]);
		while (remaining.TryDequeue(out var argument))
		{
			var (name, value) = argument.Split('=', 2) is [var left, var right] ? (left, right) : (argument, null);
			if (argument is "--help" or "-h" or "--version")
			{
				result = new CommandLine(argument == "--version" ? ServerCommand.Version : ServerCommand.Help, []);
				error = null;
				return true;
			}
			if (argument == "--https")
			{
				configuration.Add($"--{ServerOptions.HttpsKey}=true");
			}
			else if (argument == "--operator" && command == ServerCommand.SetPassword)
			{
				account = AccountRole.Operator;
			}
			else if (ConfigurationKey(name) is { } key)
			{
				if (value is null && remaining.TryPeek(out var next) && !next.StartsWith('-'))
					value = remaining.Dequeue();
				if (string.IsNullOrWhiteSpace(value))
				{
					error = $"{name} needs a value.";
					return false;
				}
				configuration.Add($"--{key}={value}");
			}
			else if (value is not null && IsDotNetSetting(name))
			{
				configuration.Add(argument);
			}
			else
			{
				error = $"Unknown argument: {argument}";
				return false;
			}
		}

		var hasOptions = configuration.Count > 0;
		var forService = command == ServerCommand.InstallService || (command == ServerCommand.SetPassword && isRoot);
		if (forService && !configuration.Any(setting => setting.StartsWith($"--{ServerOptions.DataDirectoryKey}=", StringComparison.Ordinal)))
			configuration.Add($"--{ServerOptions.DataDirectoryKey}={ServerOptions.ServiceDataDirectory}");

		result = new CommandLine(command, [.. configuration]) { HasOptions = hasOptions, Account = account };
		error = null;
		return true;
	}

	/// <summary>
	/// A setting in a section of .NET's configuration, for example <c>--Logging:Console:FormatterName=systemd</c>,
	/// or one that the in-memory host of the tests passes to the program.
	/// </summary>
	private static bool IsDotNetSetting(string name) =>
		name.StartsWith("--", StringComparison.Ordinal)
		&& (name.Contains(':') || name is "--Fossegrim" or "--environment" or "--contentRoot" or "--applicationName");

	private static string? ConfigurationKey(string option) => option switch
	{
		"--data-dir" => ServerOptions.DataDirectoryKey,
		"--listen" => ServerOptions.ListenKey,
		"--certificate" => ServerOptions.CertificateKey,
		"--certificate-key" => ServerOptions.CertificateKeyKey,
		_ => null,
	};
}
