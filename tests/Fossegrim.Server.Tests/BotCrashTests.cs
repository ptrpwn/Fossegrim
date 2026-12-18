using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>What happens when a bot cannot handle what happens to it.</summary>
public sealed class BotCrashTests : BotTest
{
	[Fact]
	public async Task CrashedBotStartsAgain()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;

		connection.Crash();

		await connection.Left();
		(await connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);
	}

	[Fact]
	public async Task FiveCrashesInFiveMinutesFailTheBot()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var crashing = await BotClient.Create(server, owner, Settings);
		var other = await BotClient.Create(server, owner, Settings);
		var connection = server.Voice.Connections[0];
		await ConnectSuccessfully(server.Voice.Connections[1], other);
		await ConnectSuccessfully(connection, crashing);

		for (var crash = 1; crash < 5; crash++)
		{
			await CrashAndReconnect(connection, crashing);
			Clock.Advance(TimeSpan.FromMinutes(1));
		}
		connection.Crash();

		var failed = await crashing.Reaches(ConnectionState.Failed);
		Assert.Equal("The bot crashed 5 times in 5 minutes.", failed.Connection.Reason);
		Assert.Equal(ConnectionState.Connected, (await other.State()).Connection.State);
		Assert.False(connection.HasNextAttempt);
		await ConnectSuccessfully(connection, crashing);
	}

	[Fact]
	public async Task CrashesOverMoreThanFiveMinutesDoNotFailTheBot()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(connection, bot);

		await CrashAndReconnect(connection, bot);
		Clock.Advance(TimeSpan.FromMinutes(5));
		for (var crash = 2; crash <= 5; crash++)
			await CrashAndReconnect(connection, bot);
	}

	private static async Task CrashAndReconnect(FakeVoiceConnection connection, BotClient bot)
	{
		connection.Crash();
		await connection.Left();
		(await connection.NextAttempt()).Succeed();
		await bot.Has(state => state.Connection.State == ConnectionState.Connected && connection.IsConnected);
	}
}
