using Fossegrim.Server.Configuration;
using System.Text;
using System.Text.RegularExpressions;

namespace Fossegrim.Server.Installation;

/// <summary>What the service runs.</summary>
internal sealed record ServiceDefinition(string ProgramFile, ServerOptions Options)
{
	/// <summary>The options of the server, as on its command line.</summary>
	public IReadOnlyList<string> Arguments =>
	[
		"--data-dir", Options.DataDirectory,
		.. Options.Listen is { } listen ? (string[])["--listen", listen.ToString()] : [],
		.. Options.Certificate is { } files ? (string[])["--certificate", files.Certificate, "--certificate-key", files.Key]
			: Options.Https ? (string[])["--https"]
			: [],
	];
}

/// <summary>The systemd unit of the service, sandboxed so that the server can change nothing but its data.</summary>
internal static partial class SystemdUnit
{
	public const string Name = "fossegrim.service";
	public const string FilePath = "/etc/systemd/system/" + Name;
	public const string User = "fossegrim";

	/// <summary>The directory for which systemd creates and owns the data directory itself.</summary>
	private const string StateDirectoryParent = "/var/lib";

	public static string Text(ServiceDefinition service)
	{
		var port = service.Options.Listen?.Port ?? ServerOptions.DefaultPort;
		var dataDirectory = service.Options.DataDirectory;
		string[] commandLine = [service.ProgramFile, .. service.Arguments];

		var text = new StringBuilder();
		text.AppendLine("# Written by fossegrim-server install-service, which replaces this file when it runs again.");
		text.AppendLine($"# The web interface is on TCP port {port}. The firewall has to allow it.");
		text.AppendLine();
		text.AppendLine("[Unit]");
		text.AppendLine("Description=Fossegrim music bot for TeamSpeak");
		text.AppendLine("After=network-online.target");
		text.AppendLine("Wants=network-online.target");
		text.AppendLine();
		text.AppendLine("[Service]");
		text.AppendLine("Type=notify");
		text.AppendLine($"ExecStart={string.Join(' ', commandLine.Select(Quote))}");
		text.AppendLine($"User={User}");
		text.AppendLine($"Group={User}");
		if (StateDirectory(dataDirectory) is { } stateDirectory)
		{
			text.AppendLine($"StateDirectory={stateDirectory}");
			text.AppendLine("StateDirectoryMode=0700");
		}
		else
		{
			text.AppendLine($"ReadWritePaths={Quote(dataDirectory)}");
		}
		// The program unpacks its native libraries below $HOME otherwise, and the home of the user may be elsewhere,
		// not writable, or hidden by ProtectHome. systemd creates this directory for the user.
		text.AppendLine("CacheDirectory=fossegrim");
		text.AppendLine("Environment=DOTNET_BUNDLE_EXTRACT_BASE_DIR=/var/cache/fossegrim");
		text.AppendLine("Restart=on-failure");
		text.AppendLine("RestartSec=5");
		text.AppendLine("NoNewPrivileges=true");
		text.AppendLine("ProtectSystem=strict");
		text.AppendLine("ProtectHome=true");
		text.AppendLine("PrivateTmp=true");
		text.AppendLine("PrivateDevices=true");
		text.AppendLine("ProtectKernelTunables=true");
		text.AppendLine("ProtectKernelModules=true");
		text.AppendLine("ProtectKernelLogs=true");
		text.AppendLine("ProtectControlGroups=true");
		text.AppendLine("ProtectClock=true");
		text.AppendLine("ProtectHostname=true");
		text.AppendLine("RestrictSUIDSGID=true");
		text.AppendLine("RestrictRealtime=true");
		text.AppendLine("RestrictNamespaces=true");
		text.AppendLine("LockPersonality=true");
		text.AppendLine("UMask=0077");
		// Only root may listen on ports below 1024, unless it gives this right.
		if (port < 1024)
		{
			text.AppendLine("CapabilityBoundingSet=CAP_NET_BIND_SERVICE");
			text.AppendLine("AmbientCapabilities=CAP_NET_BIND_SERVICE");
		}
		else
		{
			text.AppendLine("CapabilityBoundingSet=");
		}
		text.AppendLine();
		text.AppendLine("[Install]");
		text.AppendLine("WantedBy=multi-user.target");
		return text.ToString();
	}

	/// <summary>The options of the server in a unit like this, as on its command line.</summary>
	public static IReadOnlyList<string> OptionsIn(string unit)
	{
		const string start = "ExecStart=";
		var line = unit.Split('\n').FirstOrDefault(line => line.StartsWith(start, StringComparison.Ordinal));
		return line is null ? [] : [.. Words().Matches(line[start.Length..]).Skip(1).Select(word => Unquote(word.Value))];
	}

	/// <summary>Whether systemd creates the data directory itself: only directly in /var/lib.</summary>
	public static bool CreatesDataDirectory(string dataDirectory) => StateDirectory(dataDirectory) is not null;

	// A path in a unit is a Linux path wherever the unit is written, so it is split at '/' and not by Path.
	private static string? StateDirectory(string dataDirectory)
	{
		var path = dataDirectory.TrimEnd('/');
		var separator = path.LastIndexOf('/');
		return separator >= 0 && path[..separator] == StateDirectoryParent ? path[(separator + 1)..] : null;
	}

	/// <summary>One word of a command line or of a list in a unit, which systemd reads back as it was.</summary>
	private static string Quote(string word)
	{
		// systemd replaces specifiers like %h and variables like $HOME.
		var escaped = word.Replace("%", "%%", StringComparison.Ordinal).Replace("$", "$$", StringComparison.Ordinal);
		if (PlainWord().IsMatch(word))
			return escaped;
		return $"\"{escaped.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
	}

	private static string Unquote(string word)
	{
		var escaped = word.StartsWith('"') ? Escaped().Replace(word[1..^1], "$1") : word;
		return escaped.Replace("%%", "%", StringComparison.Ordinal).Replace("$$", "$", StringComparison.Ordinal);
	}

	[GeneratedRegex(@"^[A-Za-z0-9/._:\-\[\]@+=,%$]+$")]
	private static partial Regex PlainWord();

	/// <summary>Up to the next space, or in quotes, where a backslash stands before what would end them.</summary>
	[GeneratedRegex("""
		"(?:[^"\\]|\\.)*"|[^\s"]+
		""")]
	private static partial Regex Words();

	[GeneratedRegex(@"\\(.)")]
	private static partial Regex Escaped();
}
