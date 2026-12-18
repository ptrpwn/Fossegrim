using System.Net;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using BotConnection = Fossegrim.Contracts.BotConnection;
using BotState = Fossegrim.Contracts.BotState;
using ConnectionState = Fossegrim.Contracts.ConnectionState;

namespace Fossegrim.Server.Tests;

public sealed class BotConnectionTests : BotTest
{
	[Fact]
	public async Task ConnectTakesTheBotToItsChannel()
	{
		var (server, bot) = await StartWithBot();

		using var response = await bot.Connect();

		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		Assert.Equal(ConnectionState.Connecting, (await response.Read<BotState>()).Connection.State);
		var attempt = await server.Voice.Connection.NextAttempt();
		Assert.Equal("ts.example.net:9988", attempt.Settings.ServerAddress);
		Assert.Equal("Music", attempt.Settings.Nickname);
		Assert.Equal("Lobby/Music", attempt.Settings.Channel);
		Assert.Equal("server-pw", attempt.Settings.ServerPassword?.Reveal());
		Assert.Equal("channel-pw", attempt.Settings.ChannelPassword?.Reveal());
		Assert.Equal(ConnectionState.Connecting, (await bot.State()).Connection.State);

		attempt.Succeed();

		var connected = await bot.Reaches(ConnectionState.Connected);
		Assert.Null(connected.Connection.Reason);
	}

	[Fact]
	public async Task DisconnectTakesTheBotOffTheServer()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);

		using var response = await bot.Disconnect();

		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		Assert.Equal(ConnectionState.Stopped, (await response.Read<BotState>()).Connection.State);
		await server.Voice.Connection.Left();
		Assert.Equal(ConnectionState.Stopped, (await bot.State()).Connection.State);
	}

	[Fact]
	public async Task BotCanConnectAgain()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		using var disconnected = await bot.Disconnect();

		await ConnectSuccessfully(server, bot);

		Assert.True(server.Voice.Connection.IsConnected);
	}

	[Fact]
	public async Task EveryChangeOfTheStateRaisesItsVersion()
	{
		var (server, bot) = await StartWithBot();
		var versions = new List<long> { (await bot.State()).Version };

		using var connecting = await bot.Connect();
		versions.Add((await connecting.Read<BotState>()).Version);
		(await server.Voice.Connection.NextAttempt()).Succeed();
		versions.Add((await bot.Reaches(ConnectionState.Connected)).Version);
		using var stopped = await bot.Disconnect();
		versions.Add((await stopped.Read<BotState>()).Version);
		using var stoppedAgain = await bot.Disconnect();

		Assert.Equal(versions.Order().Distinct(), versions);
		Assert.Equal(versions[^1], (await stoppedAgain.Read<BotState>()).Version);
	}

	[Fact]
	public async Task ConnectingTwiceIsOneAttempt()
	{
		var (server, bot) = await StartWithBot();
		using var first = await bot.Connect();
		using var second = await bot.Connect();

		Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
		(await server.Voice.Connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);
		using var third = await bot.Connect();
		Assert.Equal(ConnectionState.Connected, (await third.Read<BotState>()).Connection.State);
		Assert.False(server.Voice.Connection.HasNextAttempt);
	}

	[Fact]
	public async Task DisconnectWhileConnectingCancelsTheAttempt()
	{
		var (server, bot) = await StartWithBot();
		using var connecting = await bot.Connect();
		var attempt = await server.Voice.Connection.NextAttempt();

		using var response = await bot.Disconnect();

		Assert.Equal(ConnectionState.Stopped, (await response.Read<BotState>()).Connection.State);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt.Result);
		await server.Voice.Connection.Left();
		Assert.Equal(ConnectionState.Stopped, (await bot.State()).Connection.State);
	}

	[Fact]
	public async Task NewAttemptWaitsUntilTheOldConnectionIsClosed()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		connection.HoldDisconnect = new TaskCompletionSource();

		using var disconnected = await bot.Disconnect();
		using var connecting = await bot.Connect();
		await connection.DisconnectHeld;
		Assert.Equal(ConnectionState.Connecting, (await connecting.Read<BotState>()).Connection.State);
		Assert.False(connection.HasNextAttempt);

		// What is still reported about the old connection is not about the new attempt.
		connection.Lose("The old connection broke.");
		connection.HoldDisconnect.SetResult();
		connection.HoldDisconnect = null;
		(await connection.NextAttempt()).Succeed();

		await bot.Reaches(ConnectionState.Connected);
	}

	[Fact]
	public async Task OldConnectionThatDoesNotCloseIsGivenUp()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		connection.HoldDisconnect = new TaskCompletionSource();
		using var disconnected = await bot.Disconnect();
		using var connecting = await bot.Connect();
		await connection.DisconnectHeld;

		Clock.Advance(TimeSpan.FromSeconds(5));

		(await connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);
		connection.HoldDisconnect = null;
	}

	/// <summary>A real connection never blocks its caller, but the bot does not rely on that.</summary>
	[Fact]
	public async Task ConnectionThatBlocksDoesNotHoldUpTheBot()
	{
		var (server, bot) = await StartWithBot();
		using var block = server.Voice.Connection.BlockConnect = new ManualResetEventSlim();
		try
		{
			using var connecting = await bot.Connect().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
			await server.Voice.Connection.NextAttempt();
			using var stopped = await bot.Disconnect().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

			Assert.Equal(HttpStatusCode.Accepted, connecting.StatusCode);
			Assert.Equal(ConnectionState.Stopped, (await stopped.Read<BotState>()).Connection.State);
		}
		finally
		{
			block.Set();
		}
	}

	[Fact]
	public async Task OneBotDoesNotAffectAnother()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var first = await BotClient.Create(server, owner, Settings);
		var second = await BotClient.Create(server, owner, Settings);

		using var connecting = await second.Connect();

		Assert.Equal(ConnectionState.Connecting, (await second.State()).Connection.State);
		Assert.Equal(ConnectionState.Stopped, (await first.State()).Connection.State);
	}

	[Theory]
	[InlineData("connect")]
	[InlineData("disconnect")]
	public async Task UnknownBotAnswers404(string action)
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();

		using var response = await owner.Post($"/api/v1/bots/{Guid.NewGuid()}/{action}");

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	[Fact]
	public async Task StoppingTheServerTakesTheBotOffTheServer()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);

		await server.DisposeAsync();

		Assert.False(server.Voice.Connection.IsConnected);
	}
}
