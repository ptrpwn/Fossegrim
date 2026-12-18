using System.Net;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using ConnectionState = Fossegrim.Contracts.ConnectionState;
using PlayerState = Fossegrim.Contracts.PlayerState;
using QueueItem = Fossegrim.Contracts.QueueItem;

namespace Fossegrim.Server.Tests;

/// <summary>Links go into the queue, from the API and from chat, and the bot plays them one after the other.</summary>
public sealed class PlaybackTests : BotTest
{
	private const string Zoo = "https://www.youtube.com/watch?v=jNQXAC9IVRw";
	private const string Next = "https://youtu.be/dQw4w9WgXcQ";

	private static readonly TimeSpan ZooLength = TimeSpan.FromSeconds(19);

	[Fact]
	public async Task EnqueuedLinkIsResolvingUntilItHasItsTitle()
	{
		var (server, bot) = await StartWithBot();
		var release = server.Media.Hold(Zoo, "Me at the zoo", ZooLength);
		await using var events = await EventClient.Connect(server);

		using var response = await bot.Enqueue(Zoo);

		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		var itemId = (await response.Read<EnqueueResponse>()).ItemId;
		var resolving = await events.Next<PlaylistChanged>();
		Assert.Equal([new QueueItem(itemId, Zoo, null, null, "Web", QueueItemState.Resolving)], resolving.Queue);

		release.SetResult();

		var resolved = await events.Next<PlaylistChanged>();
		Assert.Equal([new QueueItem(itemId, Zoo, "Me at the zoo", ZooLength, "Web", QueueItemState.Ready)], resolved.Queue);
		Assert.True(resolved.Version > resolving.Version);
		Assert.Equal(resolved.Queue, await bot.Queue());
	}

	[Theory]
	[InlineData("https://example.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://youtube.com.example.net/watch?v=jNQXAC9IVRw")]
	[InlineData("ftp://www.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("file:///etc/passwd")]
	[InlineData("https://exa mple.com/watch")]
	[InlineData("")]
	[InlineData("   ")]
	public async Task OnlyLinksToYouTubeAreAccepted(string query)
	{
		var (_, bot) = await StartWithBot();

		using var response = await bot.Enqueue(query);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Empty(await bot.Queue());
	}

	[Fact]
	public async Task RefusedLinkNeverReachesTheMediaSource()
	{
		var (server, bot) = await StartWithBot();

		using var response = await bot.Enqueue("https://192.168.1.1/admin");

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Empty(server.Media.Resolved);
	}

	[Fact]
	public async Task AddInTheChannelIsConfirmedInTheChannel()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		var connection = server.Voice.Connection;

		connection.Say($"!add {Zoo}");

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Added: Me at the zoo (0:\u206019), number 1 in the playlist"), await connection.NextChat());
		var item = Assert.Single(await bot.Queue());
		Assert.Equal(new QueueItem(item.Id, Zoo, "Me at the zoo", ZooLength, "Alice", QueueItemState.Ready), item);
	}

	[Fact]
	public async Task PrivateAddIsConfirmedPrivately()
	{
		var (server, _) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		var connection = server.Voice.Connection;

		connection.Say($"!ADD   {Zoo}  ", isPrivate: true);

		Assert.Equal(new SentChat(new ChatTarget.User("7"), "Added: Me at the zoo (0:\u206019), number 1 in the playlist"), await connection.NextChat());
	}

	[Fact]
	public async Task RefusedLinkFromTheChannelIsAnsweredPrivately()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!play https://example.com/song.mp3");

		Assert.Equal(new SentChat(new ChatTarget.User("7"), "Only YouTube links can be played."), await connection.NextChat());
		Assert.Empty(await bot.Queue());
		Assert.Empty(server.Media.Resolved);
	}

	[Fact]
	public async Task LinkWithoutTrackIsRemovedAndTheRequesterIsToldPrivately()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say($"!play {Zoo}");

		Assert.Equal(new SentChat(new ChatTarget.User("7"), $"Cannot play {Zoo}: This video is unavailable."),
			await connection.NextChat());
		await bot.Has(state => state.Queue.Count == 0, "with an empty queue");
	}

	[Fact]
	public async Task LinkWithoutTrackIsRemovedWithANotification()
	{
		var (server, bot) = await StartWithBot();
		await using var events = await EventClient.Connect(server);

		using var response = await bot.Enqueue(Zoo);

		var notification = await events.NextOf<Notification>();
		Assert.Equal(new Notification(NotificationKind.NotFound, $"Cannot play {Zoo}: This video is unavailable.", bot.Id)
		{
			Track = Zoo,
			Reason = PlaybackProblem.Unavailable,
			SourceSays = "This video is unavailable.",
		}, notification);
		Assert.Empty(await bot.Queue());
	}

	[Fact]
	public async Task OtherMessagesAreIgnored()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		var connection = server.Voice.Connection;

		connection.Say($"play {Zoo}");
		connection.Say($"!exec {Zoo}");
		connection.Say($"!add {Zoo}");

		Assert.Equal("Added: Me at the zoo (0:\u206019), number 1 in the playlist", (await connection.NextChat()).Text);
		Assert.Single(await bot.Queue());
	}

	[Fact]
	public async Task IdleBotPlaysWhatIsAdded()
	{
		var (server, bot) = await StartWithBot();
		var track = server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		await using var events = await EventClient.Connect(server);

		using var response = await bot.Enqueue(Zoo);
		var itemId = (await response.Read<EnqueueResponse>()).ItemId;

		var opened = await server.Media.NextOpened();
		Assert.Equal(TimeSpan.Zero, opened.Start);
		Assert.Equal([track], server.Media.Streamed);
		Assert.Same(opened, await connection.FakeAudio.NextPlayed());
		Assert.Equal(PlayerState.Starting, (await bot.State()).Player.State);

		connection.FakeAudio.Start();

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Now playing: Me at the zoo, requested by Web"),
			await connection.NextChat());
		Assert.Equal("Me at the zoo", await connection.NextDescription());
		var playing = await bot.Plays(PlayerState.Playing);
		var current = new QueueItem(itemId, Zoo, "Me at the zoo", ZooLength, "Web", QueueItemState.Ready);
		Assert.Equal(new NowPlaying(PlayerState.Playing, current, 50, TimeSpan.Zero, Contracts.RepeatMode.Off), playing.Player);
		Assert.Empty(playing.Queue);
		Assert.Equal(new NowPlaying(PlayerState.Starting, current, 50, TimeSpan.Zero, Contracts.RepeatMode.Off), (await events.NextOf<NowPlayingChanged>()).Player);
		Assert.Equal(new NowPlaying(PlayerState.Playing, current, 50, TimeSpan.Zero, Contracts.RepeatMode.Off), (await events.NextOf<NowPlayingChanged>()).Player);
	}

	[Fact]
	public async Task AudioNeverPassesThroughTheBot()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		await ConnectSuccessfully(server, bot);

		using var response = await bot.Enqueue(Zoo);
		var opened = await server.Media.NextOpened();
		await server.Voice.Connection.FakeAudio.NextPlayed();
		server.Voice.Connection.FakeAudio.Start();
		await bot.Plays(PlayerState.Playing);

		Assert.Equal(0, opened.Reads);
	}

	[Fact]
	public async Task NextItemStartsWhenATrackHasEnded()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		server.Media.Add(Next, "Never Gonna Give You Up", TimeSpan.FromSeconds(213));
		await ConnectSuccessfully(server, bot);
		var audio = server.Voice.Connection.FakeAudio;
		using var first = await bot.Enqueue(Zoo);
		var firstSource = await audio.NextPlayed();
		audio.Start();
		await bot.Plays(PlayerState.Playing);
		using var second = await bot.Enqueue(Next);
		await bot.Has(state => state.Queue is [{ State: QueueItemState.Ready }], "with the next item resolved");

		audio.End();

		var secondSource = await audio.NextPlayed();
		Assert.NotSame(firstSource, secondSource);
		var starting = await bot.Plays(PlayerState.Starting);
		Assert.Equal("Never Gonna Give You Up", starting.Player.Current?.Title);
		Assert.Empty(starting.Queue);
		audio.Start();
		await bot.Plays(PlayerState.Playing);
	}

	[Fact]
	public async Task BotIsIdleWhenTheQueueIsEmpty()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		using var response = await bot.Enqueue(Zoo);
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();
		Assert.Equal("Me at the zoo", await connection.NextDescription());

		connection.FakeAudio.End();

		var idle = await bot.Plays(PlayerState.Idle);
		Assert.Null(idle.Player.Current);
		Assert.Equal("", await connection.NextDescription());
		await connection.FakeAudio.Stopped();
	}

	[Fact]
	public async Task ItemWhoseStreamCannotBeOpenedIsSkipped()
	{
		var (server, bot) = await StartWithBot();
		var release = server.Media.Hold(Zoo, "Me at the zoo", ZooLength);
		server.Media.Add(Next, "Never Gonna Give You Up");
		server.Media.BreakStream(Zoo, "The video is private.");
		await ConnectSuccessfully(server, bot);
		using var first = await bot.Enqueue(Zoo);
		using var second = await bot.Enqueue(Next);
		await bot.Has(state => state.Queue is [{ State: QueueItemState.Resolving }, { State: QueueItemState.Ready }],
			"with the second item resolved");

		release.SetResult();

		var played = Assert.IsType<FakeAudioSource>(await server.Voice.Connection.FakeAudio.NextPlayed());
		Assert.Contains(Uri.EscapeDataString(Next), played.Stream.Url.AbsoluteUri);
		Assert.Equal([Zoo, Next], server.Media.Streamed.Select(track => track.Link));
		Assert.Contains(server.Logs.Entries, entry => entry.Message.Contains("The video is private.", StringComparison.Ordinal));
	}

	[Fact]
	public async Task BotThatIsNotConnectedKeepsWhatIsAddedForLater()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);

		using var response = await bot.Enqueue(Zoo);

		var state = await bot.Has(state => state.Queue is [{ State: QueueItemState.Ready }], "with the item resolved");
		Assert.Equal(PlayerState.Idle, state.Player.State);
		Assert.Empty(server.Media.Streamed);
	}

	[Fact]
	public async Task QueueSurvivesARestartOfTheServer()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		server.Media.Hold(Next, "Never Gonna Give You Up");
		using (await bot.Enqueue(Zoo))
		using (await bot.Enqueue(Next))
			await bot.Has(state => state.Queue is [{ State: QueueItemState.Ready }, { State: QueueItemState.Resolving }],
				"with the first item resolved");
		var before = await bot.Queue();
		await server.DisposeAsync();

		var restarted = StartServer(prepare: next => next.Media.Add(Next, "Never Gonna Give You Up", TimeSpan.FromSeconds(213)));
		var after = bot.On(restarted);

		var state = await after.Has(state => state.Queue.All(item => item.State == QueueItemState.Ready), "with all items resolved");
		Assert.Equal(before.Select(item => (item.Id, item.Link, item.RequestedBy)), state.Queue.Select(item => (item.Id, item.Link, item.RequestedBy)));
		Assert.Equal(["Me at the zoo", "Never Gonna Give You Up"], state.Queue.Select(item => item.Title));
		Assert.Equal([Next], restarted.Media.Resolved);
	}

	[Fact]
	public async Task ItemThatPlayedWhenTheServerStoppedWaitsWhereItWasAfterARestart()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		server.Media.Add(Next, "Never Gonna Give You Up");
		await ConnectSuccessfully(server, bot);
		using (await bot.Enqueue(Zoo))
		using (await bot.Enqueue(Next))
		{
			await server.Voice.Connection.FakeAudio.NextPlayed();
			server.Voice.Connection.FakeAudio.Start();
			await bot.Has(state => state.Player.State == PlayerState.Playing && state.Queue is [{ State: QueueItemState.Ready }],
				"playing with the next item resolved");
		}
		server.Voice.Connection.FakeAudio.Progress(TimeSpan.FromSeconds(7));
		await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(7), "at 7 seconds");
		await server.DisposeAsync();
		await server.Voice.Connection.FakeAudio.Stopped();

		var after = bot.On(StartServer());

		var state = await after.State();
		Assert.Equal((PlayerState.Paused, Zoo, TimeSpan.FromSeconds(7)), (state.Player.State, state.Player.Current?.Link, state.Player.Position));
		Assert.Equal([Next], state.Queue.Select(item => item.Link));
	}
}
