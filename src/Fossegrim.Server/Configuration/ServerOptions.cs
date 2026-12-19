using System.Net;
using System.Net.Sockets;

namespace Fossegrim.Server.Configuration;

/// <summary>The settings the server needs before it starts. Everything else is in the database.</summary>
/// <param name="Listen"><c>null</c> for <see cref="DefaultPort"/> on all addresses of the machine.</param>
/// <param name="Https">Whether the web interface is HTTPS. Without <paramref name="Certificate"/> the server makes one itself.</param>
internal sealed record ServerOptions(string DataDirectory, IPEndPoint? Listen, bool Https, CertificateFiles? Certificate = null)
{
	public const string DataDirectoryKey = "Fossegrim:DataDir";
	public const string ListenKey = "Fossegrim:Listen";
	public const string HttpsKey = "Fossegrim:Https";
	public const string CertificateKey = "Fossegrim:Certificate";
	public const string CertificateKeyKey = "Fossegrim:CertificateKey";

	public const int DefaultPort = 5480;

	/// <summary>The data directory of the service.</summary>
	public const string ServiceDataDirectory = "/var/lib/fossegrim";

	public static ServerOptions Read(IConfiguration configuration)
	{
		var certificate = ReadCertificate(configuration[CertificateKey], configuration[CertificateKeyKey]);
		return new ServerOptions(
			Path.GetFullPath(configuration[DataDirectoryKey] is { Length: > 0 } configured ? configured : DefaultDataDirectory()),
			ReadListen(configuration[ListenKey]),
			certificate is not null || configuration.GetValue<bool>(HttpsKey),
			certificate);
	}

	private static CertificateFiles? ReadCertificate(string? certificate, string? key) => (certificate, key) switch
	{
		(null or "", null or "") => null,
		({ Length: > 0 }, { Length: > 0 }) => new CertificateFiles(Path.GetFullPath(certificate), Path.GetFullPath(key)),
		_ => throw new CommandException("--certificate and --certificate-key need each other."),
	};

	/// <summary>What systemd set up for the service that runs this, or a directory of the current user.</summary>
	private static string DefaultDataDirectory()
	{
		if (Environment.GetEnvironmentVariable("STATE_DIRECTORY") is { Length: > 0 } stateDirectory)
			return stateDirectory.Split(':')[0];
		var parent = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
		return parent.Length > 0
			? Path.Combine(parent, "fossegrim")
			: throw new CommandException("No data directory found for the current user. Set one with --data-dir.");
	}

	private static IPEndPoint? ReadListen(string? configured)
	{
		if (string.IsNullOrEmpty(configured))
			return null;

		var endPoint = !HasIPv6Port(configured) && IPAddress.TryParse(configured, out var address) ? new IPEndPoint(address, DefaultPort)
			: IPEndPoint.TryParse(configured, out var parsed) ? parsed
			: null;
		if (endPoint is null || IsAbbreviated(endPoint.Address, configured))
			throw new CommandException($"'{configured}' is not an address to listen on. Example: 0.0.0.0:{DefaultPort}");
		return endPoint;
	}

	// .NET ignores the port of an IPv6 address when it reads it as an address without port.
	private static bool HasIPv6Port(string text) => text.Contains("]:", StringComparison.Ordinal);

	// .NET also reads a single number as an IPv4 address, so a port alone would become an address nobody meant.
	private static bool IsAbbreviated(IPAddress address, string text) =>
		address.AddressFamily == AddressFamily.InterNetwork && !text.StartsWith(address.ToString(), StringComparison.Ordinal);
}

/// <summary>A certificate with its issuers, and its private key, each in a PEM file.</summary>
internal sealed record CertificateFiles(string Certificate, string Key);
