using Fossegrim.Contracts;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>What the player does when the bot connects, loses its connection and comes back.</summary>
public sealed class PlayerConnectionTests : PlayerTest
{
	[Fact]
	public async Task LostConnectionPausesAndTheTrackGoesOnAtItsPositionAfterReconnecting()
	{
		var (server, bot) = await StartWithBot();
		await AnnounceTracks(server);
		var connection = server.Voice.Connection;
		var item = await Playing(server, bot);
		var source = await server.Media.NextOpened();
		connection.FakeAudio.Progress(TimeSpan.FromSeconds(12));
		await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(12), "at 12 seconds");

		connection.Lose("The server stopped.");

		var paused = await bot.Has(state => state.Player.State == PlayerState.Paused, "paused");
		Assert.Equal((item, TimeSpan.FromSeconds(12)), (paused.Player.Current?.Id, paused.Player.Position));
		Assert.True(source.IsDisposed);
		Assert.Null(connection.FakeAudio.Current);

		await Reconnect(bot, connection);

		var opened = await server.Media.NextOpened();
		Assert.Equal(TimeSpan.FromSeconds(12), opened.Start);
		Assert.Equal(2, server.Media.Streamed.Count);
		Assert.Same(opened, await connection.FakeAudio.NextPlayed());
		connection.FakeAudio.Start();
		var playing = await bot.Plays(PlayerState.Playing);
		Assert.Equal(item, playing.Player.Current?.Id);
		Assert.Equal("Me at the zoo", await connection.NextDescription());
		Assert.Single(connection.SentChats);
	}

	[Fact]
	public async Task QueueThatWaitedStartsWhenTheBotConnects()
	{
		var (server, bot) = await StartWithBot();
		var item = await Queued(server, bot, Zoo, "Me at the zoo");

		await ConnectSuccessfully(server, bot);

		await server.Voice.Connection.FakeAudio.NextPlayed();
		var state = await bot.Plays(PlayerState.Starting);
		Assert.Equal(item, state.Player.Current?.Id);
	}

	[Fact]
	public async Task PausedTrackStaysPausedAfterReconnectingAndGoesOnAtItsPositionWhenResumed()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		connection.FakeAudio.Progress(TimeSpan.FromSeconds(5));
		await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(5), "at 5 seconds");
		using (await bot.Player("pause"))
		{
		}
		connection.Lose("The server stopped.");
		await Reconnect(bot, connection);
		Assert.Equal(PlayerState.Paused, (await bot.State()).Player.State);

		using var resumed = await bot.Player("resume");

		Assert.Equal(PlayerState.Starting, (await resumed.Read<NowPlaying>()).State);
		await server.Media.NextOpened();
		Assert.Equal(TimeSpan.FromSeconds(5), (await server.Media.NextOpened()).Start);
	}

	[Fact]
	public async Task StoppedPlayerDoesNotStartWhenTheBotConnectsAgain()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		using (await bot.Player("stop"))
		{
		}

		connection.Lose("The server stopped.");
		await Reconnect(bot, connection);

		Assert.Equal(PlayerState.Idle, (await bot.State()).Player.State);
		Assert.Equal(1, server.Media.OpenedCount);
	}

	[Fact]
	public async Task TrackThatIsStartingWhenTheConnectionIsLostStartsAgainAfterReconnecting()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		server.Media.Add(Zoo, "Me at the zoo");
		var held = server.Media.HoldStream(Zoo);
		await ConnectSuccessfully(server, bot);
		using (await bot.Enqueue(Zoo))
			await held.Asked;

		connection.Lose("The server stopped.");

		await held.GivenUp;
		await bot.Plays(PlayerState.Paused);
		await Reconnect(bot, connection);
		await connection.FakeAudio.NextPlayed();
		Assert.Equal(2, server.Media.Streamed.Count);
	}

	/// <summary>Lets the bot connect again after it lost its connection.</summary>
	private async Task Reconnect(BotClient bot, FakeVoiceConnection connection)
	{
		await bot.Reaches(ConnectionState.Backoff);
		Clock.Advance(TimeSpan.FromSeconds(1));
		(await connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);
	}
}
