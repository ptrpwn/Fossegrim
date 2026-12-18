using System.Net;
using Fossegrim.Contracts;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>Pause, resume, skip, stop and volume from the API.</summary>
public sealed class PlayerControlTests : PlayerTest
{
	[Fact]
	public async Task PauseHoldsTheTrackAndResumeGoesOn()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var item = await Playing(server, bot, Zoo);

		using var paused = await bot.Player("pause");

		Assert.Equal(PlayerState.Paused, (await paused.Read<NowPlaying>()).State);
		Assert.True(audio.Paused);
		Assert.NotNull(audio.Current);

		using var resumed = await bot.Player("resume");

		Assert.Equal(PlayerState.Playing, (await resumed.Read<NowPlaying>()).State);
		Assert.False(audio.Paused);
		Assert.Equal(item, (await bot.State()).Player.Current?.Id);
	}

	[Fact]
	public async Task SkipStopsTheCurrentTrackAndPlaysTheNext()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var first = await Playing(server, bot);
		var firstSource = Assert.IsType<FakeAudioSource>(audio.Current);
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");

		using var response = await bot.Player("skip", new { currentItemId = first });

		var player = await response.Read<NowPlaying>();
		Assert.Equal(PlayerState.Starting, player.State);
		Assert.Equal(second, player.Current?.Id);
		Assert.True(firstSource.IsDisposed);
		Assert.NotSame(firstSource, await audio.NextPlayed());
	}

	[Fact]
	public async Task TwoSkipsOfTheSameTrackSkipOneTrack()
	{
		var (server, bot) = await StartWithBot();
		var first = await Playing(server, bot);
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");
		var third = await Queued(server, bot, Third, "Gangnam Style");

		var responses = await Task.WhenAll(
			bot.Player("skip", new { currentItemId = first }), bot.Player("skip", new { currentItemId = first }));

		Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(response => response.StatusCode).Order());
		var state = await bot.State();
		Assert.Equal(second, state.Player.Current?.Id);
		Assert.Equal([third], state.Queue.Select(item => item.Id));
	}

	[Fact]
	public async Task SkipWhilePausedPlaysTheNextTrack()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var first = await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		using (await bot.Player("pause"))
		{
		}

		using var response = await bot.Player("skip", new { currentItemId = first });

		await audio.NextPlayed();
		Assert.False(audio.Paused);
		audio.Start();
		var state = await bot.Plays(PlayerState.Playing);
		Assert.Equal("Never Gonna Give You Up", state.Player.Current?.Title);
	}

	[Fact]
	public async Task SkipWithoutTheCurrentItemIsRefused()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);

		using var response = await bot.Player("skip");

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal(PlayerState.Playing, (await bot.State()).Player.State);
	}

	[Fact]
	public async Task StopDropsTheCurrentTrackAndKeepsTheQueue()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		var source = Assert.IsType<FakeAudioSource>(connection.FakeAudio.Current);
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");

		using var response = await bot.Player("stop");

		Assert.Equal(new NowPlaying(PlayerState.Idle, null, 50, TimeSpan.Zero, Contracts.RepeatMode.Off), await response.Read<NowPlaying>());
		Assert.True(source.IsDisposed);
		Assert.Null(connection.FakeAudio.Current);
		Assert.Equal("", await connection.NextDescription());
		Assert.Equal([second], (await bot.Queue()).Select(item => item.Id));
	}

	[Fact]
	public async Task AfterAStopNothingPlaysUntilPlayStartsTheSameTrackAgain()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		await Playing(server, bot);
		var release = server.Media.Hold(Next, "Never Gonna Give You Up");
		using (await bot.Enqueue(Next))
		using (await bot.Player("stop"))
			release.SetResult();
		await bot.Has(state => state.Queue is [{ State: QueueItemState.Ready }], "with the next item resolved");
		Assert.Equal(PlayerState.Idle, (await bot.State()).Player.State);

		using var response = await bot.Player("play");

		Assert.Equal(PlayerState.Starting, (await response.Read<NowPlaying>()).State);
		await audio.NextPlayed();
		audio.Start();
		var state = await bot.Plays(PlayerState.Playing);
		Assert.Equal("Me at the zoo", state.Player.Current?.Title);
		Assert.Equal(["Never Gonna Give You Up"], state.Queue.Select(item => item.Title));
	}

	[Fact]
	public async Task PlayWithAnEmptyQueueIsRefused()
	{
		var (_, bot) = await StartWithBot();

		using var response = await bot.Player("play");

		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
	}

	[Fact]
	public async Task VolumeIsHalfUntilSomeoneChangesIt()
	{
		var (server, bot) = await StartWithBot();

		var state = await bot.Has(state => state.Player.Volume == 50, "at half volume");

		Assert.Equal(50, server.Voice.Connection.FakeAudio.Volume);
		Assert.Equal(PlayerState.Idle, state.Player.State);
	}

	[Fact]
	public async Task VolumeChangesWhatPlays()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);

		using var response = await bot.Volume(30);

		var player = await response.Read<NowPlaying>();
		Assert.Equal(30, player.Volume);
		Assert.Equal(PlayerState.Playing, player.State);
		Assert.Equal(30, server.Voice.Connection.FakeAudio.Volume);
		Assert.Equal(30, (await bot.State()).Player.Volume);
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(101)]
	[InlineData("loud")]
	[InlineData(null)]
	public async Task VolumeOutsideOfZeroTo100IsRefused(object? volume)
	{
		var (server, bot) = await StartWithBot();

		using var response = await bot.Volume(volume!);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal(50, (await bot.State()).Player.Volume);
	}

	[Fact]
	public async Task RemovedItemLeavesTheQueue()
	{
		var (server, bot) = await StartWithBot();
		var first = await Queued(server, bot, Zoo, "Me at the zoo");
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");

		using var response = await bot.Remove(first);

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal([second], (await bot.Queue()).Select(item => item.Id));
	}

	[Fact]
	public async Task RemovingAnItemThatIsNotQueuedAnswers404()
	{
		var (server, bot) = await StartWithBot();
		await Queued(server, bot, Zoo, "Me at the zoo");

		using var response = await bot.Remove(Guid.NewGuid());

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
		Assert.Single(await bot.Queue());
	}

	[Fact]
	public async Task RemovingTheCurrentItemSkipsIt()
	{
		var (server, bot) = await StartWithBot();
		var first = await Playing(server, bot);
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");

		using var response = await bot.Remove(first);

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		var state = await bot.State();
		Assert.Equal(second, state.Player.Current?.Id);
		Assert.Empty(state.Queue);
	}

	[Fact]
	public async Task PositionIsSentAtMostAboutOncePerSecond()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var item = await Playing(server, bot);
		await using var events = await EventClient.Connect(server);

		audio.Progress(TimeSpan.FromSeconds(1));
		var first = await events.NextOf<PlayerPositionChanged>();
		audio.Progress(TimeSpan.FromSeconds(1.5));
		// Once the bot has answered, it has handled what came before.
		using (await bot.Volume(60))
		{
		}
		Clock.Advance(TimeSpan.FromSeconds(1));
		audio.Progress(TimeSpan.FromSeconds(2));

		Assert.Equal((bot.Id, item, TimeSpan.FromSeconds(1)), (first.BotId, first.ItemId, first.Position));
		Assert.Equal(60, (await events.Next<NowPlayingChanged>()).Player.Volume);
		var second = await events.Next<PlayerPositionChanged>();
		Assert.Equal(TimeSpan.FromSeconds(2), second.Position);
		Assert.True(second.Version > first.Version);
		Assert.Equal(TimeSpan.FromSeconds(2), (await bot.State()).Player.Position);
	}

	[Fact]
	public async Task TrackThatWasPausedJustBeforeItsFirstAudioIsAnnouncedAndGoesOnWhenResumed()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		server.Media.Add(Zoo, "Me at the zoo");
		await ConnectSuccessfully(server, bot);
		using (await bot.Enqueue(Zoo))
			await connection.FakeAudio.NextPlayed();
		using (await bot.Player("pause"))
			Assert.True(connection.FakeAudio.Paused);

		connection.FakeAudio.Start();

		Assert.StartsWith("Now playing: Me at the zoo", (await connection.NextChat()).Text);
		Assert.Equal(PlayerState.Paused, (await bot.State()).Player.State);
		using var resumed = await bot.Player("resume");
		Assert.Equal(PlayerState.Playing, (await resumed.Read<NowPlaying>()).State);
		Assert.False(connection.FakeAudio.Paused);
	}
}
