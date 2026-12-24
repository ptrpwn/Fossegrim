using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>
/// Nothing can be played for a while, for example because YouTube takes the server for a bot. The bot stops instead of
/// going through the whole playlist, and nobody loses it.
/// </summary>
public sealed class OutageTests : PlayerTest
{
	private static readonly MediaFailure Blocked = new(MediaProblem.Blocked, "Sign in to confirm you’re not a bot.");

	private const string StoppedText = "Nothing can be played right now, so I stopped. The playlist stays, !play tries again. Reason: ";

	[Fact]
	public async Task BotStopsAfterThreeTracksAndKeepsThePlaylist()
	{
		var (server, bot) = await StartWithBot();
		var current = await Playing(server, bot);
		var queued = await QueueTracks(server, bot, 30);
		await using var events = await EventClient.Connect(server);
		server.Media.Outage = Blocked;
		var askedBefore = server.Media.Streamed.Count;

		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Plays(PlayerState.Idle);

		Assert.Equal(queued, (await bot.State()).Queue.Select(item => item.Id));
		// Each of the three may have been asked for twice: early, while the one before it played, and again at its start.
		Assert.InRange(server.Media.Streamed.Skip(askedBefore).Select(track => track.Link).Distinct().Count(), 1, 3);
		// The channel reads one message about it, and the web page why, track by track.
		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, StoppedText + "YouTube is turning this server away right now."),
			await server.Voice.Connection.NextChat());
		await WroteNothing(server);
		Assert.Equal("Track 1", (await events.NextOf<Notification>()).Track);
		Assert.Equal("Track 2", (await events.NextOf<Notification>()).Track);
		Assert.Equal(new Notification(NotificationKind.PlaybackStopped,
			"The bot stopped, because nothing can be played right now. The playlist stays. Sign in to confirm you’re not a bot.", bot.Id)
		{
			Reason = PlaybackProblem.Blocked,
			SourceSays = "Sign in to confirm you’re not a bot.",
		}, await events.NextOf<Notification>());
	}

	[Fact]
	public async Task PlayGoesOnWithThePlaylistOnceItIsOver()
	{
		var (server, bot) = await StartWithBot();
		var current = await Playing(server, bot);
		var queued = await QueueTracks(server, bot, 4);
		server.Media.Outage = Blocked;
		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Plays(PlayerState.Idle);
		server.Media.Outage = null;

		using (await bot.Player("resume"))
			await server.Voice.Connection.FakeAudio.NextPlayed();

		var state = await bot.State();
		Assert.Equal(queued[0], state.Player.Current?.Id);
		Assert.Equal(queued[1..], state.Queue.Select(item => item.Id));
	}

	/// <summary>What is found later does not start the player again, which would go through three tracks each time.</summary>
	[Fact]
	public async Task NothingStartsByItselfAfterwards()
	{
		var (server, bot) = await StartWithBot();
		var current = await Playing(server, bot);
		await QueueTracks(server, bot, 3);
		var slow = server.Media.Hold("https://youtu.be/slow", "Slow", TimeSpan.FromSeconds(100));
		using (await bot.Enqueue("https://youtu.be/slow"))
		{
		}
		server.Media.Outage = Blocked;
		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Plays(PlayerState.Idle);
		var asked = server.Media.Streamed.Count;

		slow.SetResult();

		await bot.Has(state => state.Queue.All(item => item.State == QueueItemState.Ready), "with everything resolved");
		await WroteOnlyThatItStopped(server);
		Assert.Equal(PlayerState.Idle, (await bot.State()).Player.State);
		Assert.Equal(asked, server.Media.Streamed.Count);
	}

	/// <summary>Whoever asks for a track meanwhile reads why it cannot be played. The channel need not hear of it again.</summary>
	[Fact]
	public async Task RequestThatFailsMeanwhileStartsNothing()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		var current = await Playing(server, bot);
		await QueueTracks(server, bot, 3);
		server.Media.Outage = Blocked;
		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Plays(PlayerState.Idle);
		Assert.StartsWith(StoppedText, (await connection.NextChat()).Text);
		var asked = server.Media.Streamed.Count;

		connection.Say($"!add {Next}");

		Assert.Equal(new SentChat(FakeVoiceConnection.Alice.Private, $"Cannot play {Next}: YouTube is turning this server away right now."),
			await connection.NextChat());
		await WroteNothing(server);
		Assert.Equal(PlayerState.Idle, (await bot.State()).Player.State);
		Assert.Equal(asked, server.Media.Streamed.Count);
	}

	/// <summary>Once a request can be found again, the bot tries the playlist again as well.</summary>
	[Fact]
	public async Task RequestThatIsFoundStartsThePlaylistAgain()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var current = await Playing(server, bot);
		var queued = await QueueTracks(server, bot, 3);
		server.Media.Outage = Blocked;
		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Plays(PlayerState.Idle);
		server.Media.Outage = null;

		var added = await Queued(server, bot, Next, "Never Gonna Give You Up");

		await audio.NextPlayed();
		var state = await bot.State();
		Assert.Equal(queued[0], state.Player.Current?.Id);
		Assert.Equal([queued[1], queued[2], added], state.Queue.Select(item => item.Id));
	}

	[Theory]
	[InlineData(MediaProblem.Blocked)]
	[InlineData(MediaProblem.Unreachable)]
	[InlineData(MediaProblem.ToolTooOld)]
	[InlineData(MediaProblem.ToolFailed)]
	[InlineData(MediaProblem.NoAudio)]
	[InlineData(MediaProblem.Unexpected)]
	public async Task LastTrackStaysWhenItIsNotToBlame(MediaProblem problem)
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", TimeSpan.FromSeconds(19));
		server.Media.BreakStream(Zoo, "Something is wrong.", problem);
		await ConnectSuccessfully(server, bot);

		using var response = await bot.Enqueue(Zoo);

		var item = (await response.Read<EnqueueResponse>()).ItemId;
		Assert.StartsWith(StoppedText, (await server.Voice.Connection.NextChat()).Text);
		var state = await bot.Plays(PlayerState.Idle);
		Assert.Equal([item], state.Queue.Select(queued => queued.Id));
	}

	/// <summary>One track that cannot be played says nothing about the others, whatever the reason.</summary>
	[Fact]
	public async Task TrackBeforeOneThatPlaysIsSkipped()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		var current = await Playing(server, bot);
		server.Media.BreakStream("https://youtu.be/broken", "ffmpeg could not read the stream.", MediaProblem.NoAudio);
		await Queued(server, bot, "https://youtu.be/broken", "Broken");
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");

		using (await bot.Player("skip", new { currentItemId = current }))
			await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Skipped Broken: The audio could not be read."), await connection.NextChat());
		var state = await bot.Plays(PlayerState.Playing);
		Assert.Equal(second, state.Player.Current?.Id);
		Assert.Empty(state.Queue);
	}

	/// <summary>YouTube says of every video that it is not available, for example. No reason is worth a whole playlist.</summary>
	[Fact]
	public async Task PlaylistOfWhichNothingCanBePlayedStays()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		var current = await Playing(server, bot);
		for (var number = 1; number <= 6; number++)
			server.Media.BreakStream(LinkOf(number), "This video is not available.");
		var queued = await QueueTracks(server, bot, 6);

		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Plays(PlayerState.Idle);

		Assert.Equal(queued, (await bot.State()).Queue.Select(item => item.Id));
		Assert.Equal("Skipped Track 1: This video is not available.", (await connection.NextChat()).Text);
		Assert.Equal(StoppedText + "This video is not available.", (await connection.NextChat()).Text);
	}

	/// <summary>The tracks break off as soon as they play, for example because the network is bad.</summary>
	[Fact]
	public async Task PlaylistOfWhichEverythingBreaksOffAtOnceStays()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		var current = await Playing(server, bot);
		var queued = await QueueTracks(server, bot, 5);

		using (await bot.Player("skip", new { currentItemId = current }))
		{
		}
		// Each of three is tried twice.
		for (var number = 1; number <= 6; number++)
		{
			await connection.FakeAudio.NextPlayed();
			connection.FakeAudio.Start();
			connection.FakeAudio.Progress(TimeSpan.FromSeconds(2));
			connection.FakeAudio.End(TrackEndReason.Error);
		}

		Assert.Equal(queued, (await bot.Plays(PlayerState.Idle)).Queue.Select(item => item.Id));
		Assert.Equal("Skipped Track 1: The stream broke off.", (await connection.NextChat()).Text);
		Assert.Equal(StoppedText + "The stream broke off.", (await connection.NextChat()).Text);
	}

	/// <summary>Between tracks that play, each may fail once in a while.</summary>
	[Fact]
	public async Task FailuresWithMusicInBetweenDoNotAddUp()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var current = await Playing(server, bot);
		for (var number = 1; number <= 9; number += 2)
			server.Media.BreakStream(LinkOf(number), "ffmpeg could not read the stream.", MediaProblem.NoAudio);
		var queued = await QueueTracks(server, bot, 10);

		using (await bot.Player("skip", new { currentItemId = current }))
		{
		}
		for (var number = 2; number <= 10; number += 2)
		{
			await audio.NextPlayed();
			Assert.Equal(queued[number - 1], (await bot.State()).Player.Current?.Id);
			audio.Start();
			audio.Progress(TimeSpan.FromSeconds(number * 20));
			audio.End();
		}

		Assert.Empty((await bot.Plays(PlayerState.Idle)).Queue);
	}

	/// <summary>Nobody has to search for the place in a mix of two hours.</summary>
	[Fact]
	public async Task LongMixGoesOnWhereItBrokeOff()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var mix = await Playing(server, bot, Zoo, "Two hours at the zoo", TimeSpan.FromHours(2));
		await server.Media.NextOpened();
		audio.Progress(TimeSpan.FromMinutes(70));
		await bot.Has(state => state.Player.Position == TimeSpan.FromMinutes(70), "in the middle of the mix");
		server.Media.Outage = new MediaFailure(MediaProblem.Unreachable, "Unable to download webpage.");
		audio.End(TrackEndReason.Error);
		Assert.Equal([mix], (await bot.Plays(PlayerState.Idle)).Queue.Select(item => item.Id));
		Assert.Equal(StoppedText + "YouTube cannot be reached.", (await server.Voice.Connection.NextChat()).Text);
		server.Media.Outage = null;

		using (await bot.Player("resume"))
			Assert.Equal(TimeSpan.FromMinutes(70), (await server.Media.NextOpened()).Start);

		// Only this once.
		await audio.NextPlayed();
		audio.Start();
		using (await bot.Player("skip", new { currentItemId = mix }))
			await bot.Plays(PlayerState.Idle);
		using (await bot.Player("previous"))
			Assert.Equal(TimeSpan.Zero, (await server.Media.NextOpened()).Start);
	}

	/// <summary>While everything repeats, a track is not lost because of one bad moment.</summary>
	[Fact]
	public async Task RepeatingPlaylistTriesItAgainAtTheEnd()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		using (await bot.Repeat("all"))
		{
		}
		var first = await Playing(server, bot);
		server.Media.BreakStream(LinkOf(1), "ffmpeg could not read the stream.", MediaProblem.NoAudio);
		server.Media.BreakStream(LinkOf(2), "This video is private.");
		var queued = await QueueTracks(server, bot, 4);
		using (await bot.Player("skip", new { currentItemId = first }))
			await audio.NextPlayed();
		audio.Start();
		Assert.Equal([queued[3], first], (await bot.Plays(PlayerState.Playing)).Queue.Select(item => item.Id));

		audio.Progress(TimeSpan.FromMinutes(1));

		// The private one is out for good.
		await bot.Has(state => state.Queue.Select(item => item.Id).SequenceEqual([queued[3], first, queued[0]]), "with one more item");
	}

	[Fact]
	public async Task ClearedPlaylistDoesNotComeBack()
	{
		var (server, bot, _, held) = await SecondOfThreeTried();

		using (await bot.DeletePath("queue"))
		{
		}
		using (await bot.Player("stop"))
			await held.GivenUp;

		Assert.Empty((await bot.State()).Queue);
		await WroteNothing(server);
	}

	[Fact]
	public async Task PlayerThatIsStoppedMeanwhileKeepsWhatFailed()
	{
		var (server, bot, queued, held) = await SecondOfThreeTried();

		using (await bot.Player("stop"))
			await held.GivenUp;

		var state = await bot.State();
		Assert.Equal([queued[0], queued[2]], state.Queue.Select(item => item.Id));
		Assert.Equal(queued[1], state.Played[^1].Id);
		await WroteNothing(server);
	}

	[Fact]
	public async Task ServerThatIsStoppedMeanwhileKeepsWhatFailed()
	{
		var (server, bot, queued, _) = await SecondOfThreeTried();

		await server.DisposeAsync();
		var again = bot.On(StartServer());

		var state = await again.State();
		Assert.Equal(queued[1], state.Player.Current?.Id);
		Assert.Equal([queued[0], queued[2]], state.Queue.Select(item => item.Id));
	}

	/// <summary>The first track could not be played, for a reason that is not its own, and the second one is being tried.</summary>
	private async Task<(InMemoryServer Server, BotClient Bot, Guid[] Queued, HeldStream Held)> SecondOfThreeTried()
	{
		var (server, bot) = await StartWithBot();
		var current = await Playing(server, bot);
		server.Media.BreakStream(LinkOf(1), Blocked.Detail, Blocked.Problem);
		var held = server.Media.HoldStream(LinkOf(2));
		var queued = await QueueTracks(server, bot, 3);
		using (await bot.Player("skip", new { currentItemId = current }))
			await held.Asked;
		await bot.Has(state => state.Player.Current?.Id == queued[1], "at the second one");
		return (server, bot, queued, held);
	}

	private static string LinkOf(int number) => $"https://youtu.be/track{number}";

	/// <summary>Adds tracks behind the current one.</summary>
	/// <returns>The IDs of the items, in their order.</returns>
	private static async Task<Guid[]> QueueTracks(InMemoryServer server, BotClient bot, int count)
	{
		var items = new Guid[count];
		for (var number = 1; number <= count; number++)
			items[number - 1] = await Queued(server, bot, LinkOf(number), $"Track {number}");
		return items;
	}

	private static async Task WroteOnlyThatItStopped(InMemoryServer server)
	{
		Assert.StartsWith(StoppedText, (await server.Voice.Connection.NextChat()).Text);
		await WroteNothing(server);
	}
}
