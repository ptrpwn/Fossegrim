using System.Net;
using System.Xml.Linq;
using Fossegrim.Core.Logins;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Fossegrim.Server.Tests;

public sealed class SecurityTests : ServerTest
{
	[Theory]
	[InlineData("https://example.org")]
	[InlineData("http://localhost:3000")]
	[InlineData("http://localhost")]
	[InlineData("null")]
	public async Task CorsHeadersAreAbsent(string origin)
	{
		var server = StartServer();

		using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/login");
		preflight.Headers.Add("Access-Control-Request-Method", "POST");
		preflight.Headers.Add("Access-Control-Request-Headers", "content-type, x-fossegrim");
		await AssertNoCors(server.CreateClient(), preflight);

		foreach (var path in new[] { "/", "/api/v1/status", "/api/v1/bots" })
		{
			using var anonymous = new HttpRequestMessage(HttpMethod.Get, path);
			await AssertNoCors(server.CreateClient(), anonymous);
			using var signedIn = new HttpRequestMessage(HttpMethod.Get, path);
			await AssertNoCors(server.CreateSignedInClient(), signedIn);
		}

		async Task AssertNoCors(HttpClient client, HttpRequestMessage request)
		{
			request.Headers.Add("Origin", origin);
			using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
			Assert.DoesNotContain(response.Headers, header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
		}
	}

	[Fact]
	public void OnlyThePagesStatusAndLoginAllowAnonymousAccess()
	{
		var endpoints = StartServer().Services.GetRequiredService<EndpointDataSource>().Endpoints;

		var anonymous = endpoints
			.Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
			.Select(endpoint => ((RouteEndpoint)endpoint).RoutePattern.RawText!)
			.ToList();

		Assert.Equal(["/api/v1/login", "/api/v1/status"], anonymous.Where(path => path.StartsWith("/api/", StringComparison.Ordinal)).Order());
		Assert.Contains("/", anonymous);
		Assert.DoesNotContain(anonymous, path => path.Contains('{'));
	}

	[Fact]
	public async Task PageRunsNothingFromElsewhere()
	{
		using var client = StartServer().CreateClient();

		using var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
		var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
		Assert.Contains("default-src 'none'", policy);
		Assert.Contains("script-src 'self';", policy);
		Assert.Contains("frame-ancestors 'none'", policy);
		var page = await response.Text();
		Assert.DoesNotContain("<script>", page);
		Assert.DoesNotContain(" style=", page);
		Assert.DoesNotMatch(@"(?:src|href)=""(?:https?:)?//(?!github\.com/)", page);
	}

	/// <summary>Every file the page asks for is there, with its type.</summary>
	[Fact]
	public async Task PageHasAllItsFiles()
	{
		using var client = StartServer().CreateClient();
		var page = await client.GetStringAsync("/", TestContext.Current.CancellationToken);

		var files = System.Text.RegularExpressions.Regex.Matches(page, @"(?:src|href)=""(/[^""#]+)""").Select(match => match.Groups[1].Value).ToList();

		Assert.NotEmpty(files);
		foreach (var file in files)
		{
			using var response = await client.GetAsync(file, TestContext.Current.CancellationToken);
			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			Assert.NotEqual("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
			client.DefaultRequestHeaders.IfNoneMatch.Clear();
			client.DefaultRequestHeaders.IfNoneMatch.Add(response.Headers.ETag!);
			using var again = await client.GetAsync(file, TestContext.Current.CancellationToken);
			Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
		}
	}

	[Theory]
	[InlineData("Fossegrim.Core")]
	[InlineData("Fossegrim.Contracts")]
	public void ProjectReferencesNothing(string project)
	{
		var file = XDocument.Load(Path.Combine(RepositoryRoot(), "src", project, $"{project}.csproj"));

		Assert.Equal("Microsoft.NET.Sdk", file.Root?.Attribute("Sdk")?.Value);
		Assert.DoesNotContain(file.Descendants(), element => element.Name.LocalName.EndsWith("Reference", StringComparison.Ordinal));
	}

	[Fact]
	public void CoreStartsNoProcesses()
	{
		var references = typeof(LoginService).Assembly.GetReferencedAssemblies().Select(reference => reference.Name);

		Assert.DoesNotContain("System.Diagnostics.Process", references);
	}

	[Fact]
	public void CoreDoesNotKnowHowEventsAreSent()
	{
		var references = typeof(LoginService).Assembly.GetReferencedAssemblies().Select(reference => reference.Name);

		Assert.DoesNotContain(references, name => name!.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
	}

	private static string RepositoryRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (!File.Exists(Path.Combine(directory!.FullName, "Fossegrim.slnx")))
			directory = directory.Parent;
		return directory.FullName;
	}
}
