using System.Net;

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
