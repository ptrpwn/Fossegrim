using System.Net;
using System.Net.Sockets;
using Fossegrim.Server.Configuration;

namespace Fossegrim.Server.Networking;

/// <summary>The address that people open in their browser.</summary>
internal sealed class WebAddress(ServerOptions options, IMachineAddress machine, GivenCertificate certificate)
{
	/// <param name="port">The port the server got, if the operating system has chosen it.</param>
	public string Url(int? port = null)
	{
		var listen = options.Listen;
		var isAny = listen is null || listen.Address.Equals(IPAddress.Any) || listen.Address.Equals(IPAddress.IPv6Any);
		var host = options.Certificate is not null && certificate.HostName is { } name ? name
			: isAny ? machine.Find()
			: listen!.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{listen.Address}]"
			: listen.Address.ToString();
		return $"{(options.Https ? "https" : "http")}://{host}:{port ?? listen?.Port ?? ServerOptions.DefaultPort}/";
	}
}
