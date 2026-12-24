using System.Net;
using System.Text;

namespace Fossegrim.Server.Tests;

public sealed class ProblemDetailsTests : ServerTest
{
	[Theory]
	[InlineData("application/json")]
	[InlineData("text/html")]
	public async Task ErrorsAreProblemDetailsWhateverTheClientAccepts(string accept)
	{
		using var client = StartServer().CreateClient();
		client.DefaultRequestHeaders.Add("Accept", accept);

		using var response = await client.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
	}

	/// <summary>Not an internal error, which would look like a mistake of the server in its log.</summary>
	[Theory]
	[InlineData("account", """{"currentPassword":null,"password":"another password"}""")]
	[InlineData("account", "{}")]
	[InlineData("account", "null")]
	[InlineData("operator", """{"password":null}""")]
	[InlineData("operator", """{"password":7}""")]
	[InlineData("operator", "{")]
	public async Task MalformedRequestsAreRefused(string path, string body)
	{
		var server = StartServer();
		server.SetPassword("correct horse battery");
		using var client = server.CreateSignedInClient();
		using var content = new StringContent(body, Encoding.UTF8, "application/json");

		using var response = await client.PutAsync($"/api/v1/{path}", content, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
	}

	[Theory]
	[InlineData("application/json")]
	[InlineData("text/html")]
	public async Task InternalErrorsAreProblemDetailsWithoutInternals(string accept)
	{
		var server = StartServer();
		await File.WriteAllTextAsync(Path.Combine(DataDirectory, "fossegrim.db"), new string('x', 4096), TestContext.Current.CancellationToken);
		using var client = server.CreatePageClient();
		client.DefaultRequestHeaders.Add("Accept", accept);

		using var response = await InMemoryServer.SignIn(client, "correct horse battery");

		Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
		var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		Assert.DoesNotContain("Sqlite", body, StringComparison.OrdinalIgnoreCase);
	}
}
