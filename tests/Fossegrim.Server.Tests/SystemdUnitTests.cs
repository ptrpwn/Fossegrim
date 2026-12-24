using System.Net;
using Fossegrim.Server.Configuration;
using Fossegrim.Server.Installation;

namespace Fossegrim.Server.Tests;

public sealed class SystemdUnitTests
{
	[Fact]
	public void SystemdCreatesADataDirectoryInVarLib()
	{
		var unit = Unit("/var/lib/fossegrim");

		Assert.Contains("StateDirectory=fossegrim", unit);
		Assert.DoesNotContain(unit, line => line.StartsWith("ReadWritePaths=", StringComparison.Ordinal));
	}

	// A single-file program unpacks its native libraries below $HOME unless told otherwise, and the home of the service
	// user may be missing, elsewhere, or hidden by ProtectHome.
	[Theory]
	[InlineData("/var/lib/fossegrim")]
	[InlineData("/srv/fossegrim")]
	public void NativeLibrariesAreUnpackedIntoACacheDirectoryOfTheService(string dataDirectory)
	{
		var unit = Unit(dataDirectory);

		Assert.Contains("CacheDirectory=fossegrim", unit);
		Assert.Contains("Environment=DOTNET_BUNDLE_EXTRACT_BASE_DIR=/var/cache/fossegrim", unit);
	}

	[Fact]
	public void PortsBelow1024AreAllowedWithoutRoot()
	{
		var unit = Unit("/var/lib/fossegrim", "0.0.0.0:443");

		Assert.Contains("AmbientCapabilities=CAP_NET_BIND_SERVICE", unit);
		Assert.Contains("CapabilityBoundingSet=CAP_NET_BIND_SERVICE", unit);
		Assert.Contains("User=fossegrim", unit);
	}

	[Fact]
	public void OtherPortsNeedNoCapabilities()
	{
		var unit = Unit("/var/lib/fossegrim");

		Assert.Contains("CapabilityBoundingSet=", unit);
		Assert.DoesNotContain(unit, line => line.StartsWith("AmbientCapabilities=", StringComparison.Ordinal));
	}

	[Fact]
	public void GivenCertificateIsPassedOn()
	{
		var unit = SystemdUnit.Text(new ServiceDefinition("/opt/fossegrim/fossegrim-server", new ServerOptions(
			"/var/lib/fossegrim", IPEndPoint.Parse("0.0.0.0:8443"), Https: true, new CertificateFiles("/etc/fossegrim/fullchain.pem", "/etc/fossegrim/privkey.pem"))));

		Assert.Contains("ExecStart=/opt/fossegrim/fossegrim-server --data-dir /var/lib/fossegrim --listen 0.0.0.0:8443 "
			+ "--certificate /etc/fossegrim/fullchain.pem --certificate-key /etc/fossegrim/privkey.pem\n", unit);
	}

	/// <summary>An update reads them back from the unit.</summary>
	[Theory]
	[InlineData("/var/lib/fossegrim")]
	[InlineData("/srv/my music")]
	[InlineData("/srv/100%/$HOME/%h")]
	[InlineData("/srv/a \"loud\" 100% $$ \\ one\\")]
	public void OptionsAreReadAsTheyWereWritten(string dataDirectory)
	{
		var service = new ServiceDefinition("/opt/fossegrim/fossegrim-server", new ServerOptions(
			dataDirectory, IPEndPoint.Parse("[::1]:8443"), Https: true, new CertificateFiles("/etc/my certs/a.pem", "/etc/my certs/b.pem")));

		Assert.Equal(service.Arguments, SystemdUnit.OptionsIn(SystemdUnit.Text(service)));
	}

	[Fact]
	public void UnitWithoutOptionsHasNone()
	{
		Assert.Empty(SystemdUnit.OptionsIn("[Service]\nExecStart=/opt/fossegrim/fossegrim-server \n"));
		Assert.Empty(SystemdUnit.OptionsIn(""));
	}

	private static string[] Unit(string dataDirectory, string? listen = null) =>
		SystemdUnit.Text(new ServiceDefinition("/opt/fossegrim/fossegrim-server",
			new ServerOptions(dataDirectory, listen is null ? null : IPEndPoint.Parse(listen), Https: false))).Split('\n');
}
