using System.Net;
using System.Text.Json;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

public sealed class StatusTests : ServerTest
{
	private static readonly object Settings = new { serverAddress = "ts.example.net", nickname = "Music" };

	[Fact]
	public async Task FreshServerIsHealthyWithoutBots()
	{
		using var client = StartServer().CreateClient();

		Assert.Equal(
			"""{"health":"healthy","passwordSet":true,"bots":{"total":0,"connected":0}}""",
			await StatusWithoutVersion(client));
	}

	[Fact]
	public async Task StatusCountsConnectedBots()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var first = await BotClient.Create(server, owner, Settings);
		await BotClient.Create(server, owner, Settings);

		using var _ = await first.Connect();
		(await server.Voice.Connections[0].NextAttempt()).Succeed();
		await first.Reaches(ConnectionState.Connected);

		using var anonymous = server.CreateClient();
		Assert.Equal(
			"""{"health":"healthy","passwordSet":true,"bots":{"total":2,"connected":1}}""",
			await StatusWithoutVersion(anonymous));
	}

	[Fact]
	public async Task LostDatabaseMakesTheServerUnhealthy()
	{
		var server = StartServer();
		using var client = server.CreateClient();

		File.Delete(Path.Combine(DataDirectory, "fossegrim.db"));

		Assert.Equal(
			"""{"health":"unhealthy","passwordSet":null,"bots":{"total":0,"connected":0}}""",
			await StatusWithoutVersion(client));
	}

	private static async Task<string> StatusWithoutVersion(HttpClient client)
	{
		using var response = await client.GetAsync("/api/v1/status", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var status = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(await response.Text())!;
		Assert.NotEmpty(status["version"].GetString()!);
		status.Remove("version");
		// The tools are checked in the background; ToolTests show them.
		Assert.True(status.Remove("tools"));
		return JsonSerializer.Serialize(status);
	}
}
