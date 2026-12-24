using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fossegrim.Core.Logins;
using Fossegrim.Server.Networking;
using Fossegrim.Server.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fossegrim.Server.Tests;

/// <summary>Runs the server on a real socket, because an in-memory server does not listen at all.</summary>
public sealed class ListenTests : ServerTest
{
	[Theory]
	[InlineData]
	[InlineData("--urls=http://0.0.0.0:0")]
	[InlineData("--urls=http://0.0.0.0:0", "--preferHostingUrls=true")]
	[InlineData("--http_ports=0")]
	[InlineData("--Kestrel:Endpoints:Open:Url=http://0.0.0.0:0")]
	public async Task ListensOnlyWhereTold(params string[] args)
	{
		await using var app = await StartOnSocket(args);

		var url = new Uri(Assert.Single(app.Urls));
		Assert.Equal("127.0.0.1", url.Host);
		Assert.Equal("http", url.Scheme);
	}

	[Fact]
	public async Task RequestFromLoopbackWithoutLoginIsRejected()
	{
		await using var app = await StartOnSocket();
		using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

		using var response = await client.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
	}

	[Fact]
	public async Task HttpsKeepsItsCertificate()
	{
		var first = await CertificateOfARun();
		var second = await CertificateOfARun();

		Assert.NotEmpty(first);
		Assert.Equal(first, second);
	}

	[Fact]
	public async Task PrintedAddressIsTheOneTheServerListensOn()
	{
		using var output = new StringWriter();
		await using var app = await StartOnSocket([], output);

		Assert.Contains($"Open http://{new Uri(app.Urls.Single()).Authority}/ ", output.ToString());
	}

	[Theory]
	[InlineData("not-an-address")]
	[InlineData("bot.example.net:5480")]
	// IPAddress would read a number as an IPv4 address.
	[InlineData("5480")]
	[InlineData("5480:5480")]
	// Reserved for documentation, so no machine has it.
	[InlineData("192.0.2.1:5480")]
	public async Task AddressesTheServerCannotListenOnAreRefused(string address)
	{
		var run = await CommandRun.Start(["--data-dir", DataDirectory, "--listen", address], Clock);

		Assert.Equal(1, run.ExitCode);
		Assert.Contains(address, run.Error);
	}

	/// <summary>Otherwise one visitor who guesses would keep all others out.</summary>
	[Fact]
	public async Task ProxyOnThisMachineTellsWhoGuesses()
	{
		await using var app = await StartOnSocket();
		app.Services.GetRequiredService<LoginService>().SetPassword(AccountRole.Admin, "correct horse battery");
		for (var i = 0; i < 5; i++)
			using (var wrong = await SignIn("203.0.113.5", "wrong"))
				Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

		using var paused = await SignIn("203.0.113.5", "correct horse battery");
		using var other = await SignIn("203.0.113.6", "correct horse battery");

		Assert.Equal(HttpStatusCode.TooManyRequests, paused.StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
		// The browser speaks HTTPS with the proxy, so it must not send the cookies without it.
		Assert.All(other.Headers.GetValues("Set-Cookie"), cookie => Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase));

		async Task<HttpResponseMessage> SignIn(string visitor, string password)
		{
			using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
			client.DefaultRequestHeaders.Add(OwnPagesOnly.Header, "1");
			client.DefaultRequestHeaders.Add("X-Forwarded-For", visitor);
			client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
			return await InMemoryServer.SignIn(client, password);
		}
	}

	[Fact]
	public async Task HugeRequestsAreRefused()
	{
		await using var app = await StartOnSocket();
		using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
		client.DefaultRequestHeaders.Add(OwnPagesOnly.Header, "1");

		using var response = await InMemoryServer.SignIn(client, new string('a', 1024 * 1024));

		Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
	}

	/// <summary>Let's Encrypt gives a new one every few weeks, and a restart would interrupt the music.</summary>
	[Fact]
	public async Task RenewedCertificateIsTakenOverWhileTheServerRuns()
	{
		var first = WriteCertificate("music.example.net");
		using var output = new StringWriter();
		await using var app = await StartOnSocket(GivenCertificateOptions, output, withClock: true);
		Assert.Contains("Open https://music.example.net:", output.ToString());
		Assert.Equal(first, await CertificateOf(app));

		var renewed = WriteCertificate("music.example.net");
		Assert.Equal(first, await CertificateOf(app));
		Clock.Advance(GivenCertificate.CheckInterval);
		Assert.Equal(renewed, await CertificateOf(app));

		// As when only one of the two files has been copied yet.
		File.WriteAllText(KeyFile, ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportPkcs8PrivateKeyPem());
		Clock.Advance(GivenCertificate.CheckInterval);
		Assert.Equal(renewed, await CertificateOf(app));
	}

	[Fact]
	public async Task CertificateThatCannotBeUsedIsRefusedOnStart()
	{
		WriteCertificate("music.example.net");
		File.WriteAllText(KeyFile, "nothing");

		var unusable = await CommandRun.Start(["--data-dir", DataDirectory, "--listen", "127.0.0.1:0",
			"--certificate", CertificateFile, "--certificate-key", KeyFile], Clock);
		var withoutKey = await CommandRun.Start(["--data-dir", DataDirectory, "--certificate", CertificateFile], Clock);

		Assert.Equal((1, 1), (unusable.ExitCode, withoutKey.ExitCode));
		Assert.Contains(CertificateFile, unusable.Error);
		Assert.Contains("--certificate-key", withoutKey.Error);
	}

	private string CertificateFile => Path.Combine(DataDirectory, "fullchain.pem");

	private string KeyFile => Path.Combine(DataDirectory, "privkey.pem");

	private string[] GivenCertificateOptions =>
		[$"--Fossegrim:Certificate={CertificateFile}", $"--Fossegrim:CertificateKey={KeyFile}"];

	/// <returns>The hash of the new certificate.</returns>
	private string WriteCertificate(string name)
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
		var names = new SubjectAlternativeNameBuilder();
		names.AddDnsName(name);
		request.CertificateExtensions.Add(names.Build());
		using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90));
		Directory.CreateDirectory(DataDirectory);
		File.WriteAllText(CertificateFile, certificate.ExportCertificatePem());
		File.WriteAllText(KeyFile, key.ExportPkcs8PrivateKeyPem());
		return certificate.GetCertHashString();
	}

	/// <summary>The hash of the certificate that a new run of the server shows.</summary>
	private async Task<string> CertificateOfARun()
	{
		await using var app = await StartOnSocket("--Fossegrim:Https=true");
		return await CertificateOf(app);
	}

	/// <summary>The hash of the certificate that the server shows on a new connection.</summary>
	private static async Task<string> CertificateOf(WebApplication app)
	{
		var hash = "";
		using var handler = new SocketsHttpHandler
		{
			SslOptions = new SslClientAuthenticationOptions
			{
				RemoteCertificateValidationCallback = (_, certificate, _, _) =>
				{
					hash = certificate!.GetCertHashString();
					return true;
				},
			},
		};
		using var client = new HttpClient(handler);
		using var response = await client.GetAsync(new Uri(new Uri(app.Urls.Single()), "/api/v1/status"), TestContext.Current.CancellationToken);
		response.EnsureSuccessStatusCode();
		return hash;
	}

	private Task<WebApplication> StartOnSocket(params string[] args) => StartOnSocket(args, TextWriter.Null);

	private async Task<WebApplication> StartOnSocket(string[] args, TextWriter output, bool withClock = false)
	{
		var app = ServerProgram.CreateApp(
			[$"--Fossegrim:DataDir={DataDirectory}", "--Fossegrim:Listen=127.0.0.1:0", .. args], output,
			services =>
			{
				if (withClock)
					services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
			});
		ServerProgram.Prepare(app);
		await app.StartAsync(TestContext.Current.CancellationToken);
		return app;
	}
}
