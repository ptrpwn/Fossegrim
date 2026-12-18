using System.Net;
using System.Net.Security;
using Microsoft.AspNetCore.Builder;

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

	/// <summary>The hash of the certificate that a new run of the server shows.</summary>
	private async Task<string> CertificateOfARun()
	{
		await using var app = await StartOnSocket("--Fossegrim:Https=true");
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

	private async Task<WebApplication> StartOnSocket(string[] args, TextWriter output)
	{
		var app = ServerProgram.CreateApp(
			[$"--Fossegrim:DataDir={DataDirectory}", "--Fossegrim:Listen=127.0.0.1:0", .. args], output);
		ServerProgram.Prepare(app);
		await app.StartAsync(TestContext.Current.CancellationToken);
		return app;
	}
}
