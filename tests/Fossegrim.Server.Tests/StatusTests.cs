using System.Net;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

public sealed class StatusTests : ServerTest
{
	private static readonly object Settings = new { serverAddress = "ts.example.net", nickname = "Music" };

	/// <summary>Anyone can ask, also from the internet.</summary>
	[Fact]
	public async Task StrangersLearnOnlyWhetherTheyCanSignIn()
	{
		using var client = StartServer().CreateClient();

		Assert.Equal("""{"health":"healthy","passwordSet":true}""", await client.GetStringAsync("/api/v1/status", TestContext.Current.CancellationToken));
		using var more = await client.GetAsync("/api/v1/server/status", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.Unauthorized, more.StatusCode);
	}

	[Fact]
	public async Task StatusCountsConnectedBots()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		Assert.Equal(new BotCount(0, 0), (await server.Status()).Bots);
		var first = await BotClient.Create(server, owner, Settings);
		await BotClient.Create(server, owner, Settings);

		using var _ = await first.Connect();
		(await server.Voice.Connections[0].NextAttempt()).Succeed();
		await first.Reaches(ConnectionState.Connected);

		var status = await server.Status();
		Assert.Equal(new BotCount(2, 1), status.Bots);
		Assert.Equal(ServerVersion.Text, status.Version);
	}

	[Fact]
	public async Task LostDatabaseMakesTheServerUnhealthy()
	{
		using var client = StartServer().CreateClient();

		File.Delete(Path.Combine(DataDirectory, "fossegrim.db"));

		Assert.Equal("""{"health":"unhealthy","passwordSet":null}""", await client.GetStringAsync("/api/v1/status", TestContext.Current.CancellationToken));
	}
}
