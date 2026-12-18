using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>Base of tests about one bot and its connection.</summary>
public abstract class BotTest : ServerTest
{
	private protected static readonly object Settings = new
	{
		serverAddress = "ts.example.net:9988",
		nickname = "Music",
		channel = "Lobby/Music",
		serverPassword = "server-pw",
		channelPassword = "channel-pw",
	};

	private protected static Task ConnectSuccessfully(InMemoryServer server, BotClient bot) =>
		ConnectSuccessfully(server.Voice.Connection, bot);

	private protected static async Task ConnectSuccessfully(FakeVoiceConnection connection, BotClient bot)
	{
		using var response = await bot.Connect();
		response.EnsureSuccessStatusCode();
		(await connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);
	}

	private protected async Task<(InMemoryServer Server, BotClient Bot)> StartWithBot()
	{
		var server = StartServer();
		return (server, await BotClient.Create(server, server.CreateSignedInClient(), Settings));
	}
}
