using System.Net;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using PlayerState = Fossegrim.Contracts.PlayerState;
using RepeatMode = Fossegrim.Contracts.RepeatMode;

namespace Fossegrim.Server.Tests;

/// <summary>The order things play in: now, next or at the end; back and forth; repeated and shuffled.</summary>
public sealed class PlaylistTests : PlayerTest
{
	private const string ZooTitle = "Me at the zoo";
	private const string NextTitle = "Never Gonna Give You Up";
	private const string ThirdTitle = "Gangnam Style";

	private static readonly ChatTarget Channel = ChatTarget.Channel.Instance;
	private static readonly ChatTarget Alice = new ChatTarget.User("7");

	[Fact]
	public async Task PlayStartsAtOnceAndThePlaylistGoesOnAfterwards()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		server.Media.Add(Third, ThirdTitle);

		connection.Say($"!play {Third}");
		await Starts(server, bot, ThirdTitle);

		await WroteNothing(server);
		await Shows(bot, played: [ZooTitle], current: ThirdTitle, queue: [NextTitle]);
		connection.FakeAudio.End();
		await Starts(server, bot, NextTitle);
		await Shows(bot, played: [ZooTitle, ThirdTitle], current: NextTitle, queue: []);
	}

	/// <summary>Only who searched does not know yet what it will be.</summary>
	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task PlayTellsOnceWhatASearchFound(bool isPrivate, bool announced)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);
		if (announced)
			await AnnounceTracks(server);
		server.Media.AddSearch("the zoo", Zoo, ZooTitle, TimeSpan.FromSeconds(19));

		connection.Say("!play the zoo", isPrivate: isPrivate);
		await Starts(server, bot, ZooTitle);
		// Set after the last message was sent.
		Assert.Equal(ZooTitle, await connection.NextDescription());

		var found = new SentChat(isPrivate ? Alice : Channel, "Playing: Me at the zoo (0:\u206019)");
		var starts = new SentChat(Channel, "Now playing: Me at the zoo, requested by Alice");
		Assert.Equal(isPrivate && announced ? [found, starts] : announced ? [starts] : [found], connection.SentChats);
	}

	/// <summary>The other track keeps playing until the new one is known, and the stream found with it is used at once.</summary>
	[Fact]
	public async Task PlayDoesNotAskForTheStreamASecondTime()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		server.Media.GivesStreams = true;
		var asked = server.Media.Streamed.Count;
		var release = server.Media.Hold(Next, NextTitle);

		server.Voice.Connection.Say($"!play {Next}");
		await bot.Has(state => state.Queue.Count == 1, "looking for the track");
		Assert.Equal(PlayerState.Playing, (await bot.State()).Player.State);
		release.SetResult();
		await Starts(server, bot, NextTitle);

		Assert.Equal(asked, server.Media.Streamed.Count);
	}

	[Fact]
	public async Task AddGoesToTheEndAndPlayNextToTheFront()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		server.Media.Add(Next, NextTitle);
		server.Media.Add(Third, ThirdTitle);

		connection.Say($"!add {Next}");
		await Shows(bot, played: [], current: ZooTitle, queue: [NextTitle]);
		connection.Say($"!playnext {Third}");

		await Shows(bot, played: [], current: ZooTitle, queue: [ThirdTitle, NextTitle]);
		await WroteNothing(server);
	}

	[Fact]
	public async Task AllTracksOfAPlaylistKeepTheirOrderWhenPlayedNow()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		const string list = "https://www.youtube.com/playlist?list=PL1";
		server.Media.AddPlaylist(list, [.. Enumerable.Range(1, 3).Select(i => server.Media.Track($"https://youtu.be/track{i}", $"Track {i}"))]);

		using var response = await bot.Enqueue(list, "now");
		await Starts(server, bot, "Track 1");

		await Shows(bot, played: [ZooTitle], current: "Track 1", queue: ["Track 2", "Track 3", NextTitle]);
	}

	[Fact]
	public async Task PreviousGoesBackAndNextForthAgain()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		await Queued(server, bot, Third, ThirdTitle);
		connection.Say("!next");
		await Starts(server, bot, NextTitle);
		connection.Say("!next");
		await Starts(server, bot, ThirdTitle);
		await Shows(bot, played: [ZooTitle, NextTitle], current: ThirdTitle, queue: []);

		connection.Say("!previous");
		await Starts(server, bot, NextTitle);
		await Shows(bot, played: [ZooTitle], current: NextTitle, queue: [ThirdTitle]);
		connection.Say("!prev");
		await Starts(server, bot, ZooTitle);
		await Shows(bot, played: [], current: ZooTitle, queue: [NextTitle, ThirdTitle]);

		connection.Say("!next");
		await Starts(server, bot, NextTitle);
		await Shows(bot, played: [ZooTitle], current: NextTitle, queue: [ThirdTitle]);
	}

	/// <summary>Asking for a stream takes seconds, and the bot had one just before.</summary>
	[Fact]
	public async Task GoingBackAndForthUsesTheStreamsOfBefore()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		using (await bot.Player("skip", new { currentItemId = (await bot.State()).Player.Current!.Id }))
			await Starts(server, bot, NextTitle);
		var asked = server.Media.Streamed.Count;

		using (await bot.Player("previous"))
			await Starts(server, bot, ZooTitle);
		using (await bot.Player("skip", new { currentItemId = (await bot.State()).Player.Current!.Id }))
			await Starts(server, bot, NextTitle);
		Assert.Equal(asked, server.Media.Streamed.Count);

		// Their addresses expire.
		Clock.Advance(TimeSpan.FromHours(1));
		using (await bot.Player("previous"))
			await Starts(server, bot, ZooTitle);
		Assert.Contains(Zoo, server.Media.Streamed.Skip(asked).Select(track => track.Link));
	}

	[Fact]
	public async Task PreviousWithNothingBeforeItIsRefused()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);

		using var response = await bot.Player("previous");
		server.Voice.Connection.Say("!previous");

		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Equal(new SentChat(Alice, "Nothing played before."), await server.Voice.Connection.NextChat());
		await Shows(bot, played: [], current: ZooTitle, queue: []);
	}

	[Fact]
	public async Task PreviousWorksAfterThePlaylistHasEnded()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		server.Voice.Connection.FakeAudio.End();
		await Shows(bot, played: [ZooTitle], current: null, queue: []);

		using var response = await bot.Player("previous");
		response.EnsureSuccessStatusCode();
		await Starts(server, bot, ZooTitle);

		await Shows(bot, played: [], current: ZooTitle, queue: []);
	}

	[Fact]
	public async Task JumpTakesATrackOutOfTurn()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		var third = await Queued(server, bot, Third, ThirdTitle);

		server.Voice.Connection.Say("!jump 2");
		await Starts(server, bot, ThirdTitle);
		await Shows(bot, played: [ZooTitle], current: ThirdTitle, queue: [NextTitle]);

		using var again = await bot.Post($"queue/{third}/play");
		Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
	}

	/// <summary>Without a search before it, the number is one of the playlist.</summary>
	[Fact]
	public async Task PlayWithANumberTakesItFromThePlaylist()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		await Queued(server, bot, Third, ThirdTitle);

		server.Voice.Connection.Say("!play 2");
		await Starts(server, bot, ThirdTitle);

		await Shows(bot, played: [ZooTitle], current: ThirdTitle, queue: [NextTitle]);
	}

	[Fact]
	public async Task RepeatOneStartsTheSameTrackAgain()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var item = await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		server.Voice.Connection.Say("!repeat one");
		await bot.Has(state => state.Player.Repeat == RepeatMode.One, "repeating the track");
		await WroteNothing(server);
		audio.Progress(TimeSpan.FromSeconds(19));

		audio.End();
		await Starts(server, bot, ZooTitle);

		Assert.Equal((RepeatMode.One, item), ((await bot.State()).Player.Repeat, (await bot.State()).Player.Current!.Id));
		await Shows(bot, played: [], current: ZooTitle, queue: [NextTitle]);
	}

	/// <summary>Without saying how, nobody knows what it was before.</summary>
	[Fact]
	public async Task RepeatAloneTellsWhatItIsNow()
	{
		var (server, bot) = await StartWithBot();

		server.Voice.Connection.Say("!repeat");
		Assert.Equal(new SentChat(Channel, "Repeat: the whole playlist."), await server.Voice.Connection.NextChat());
		server.Voice.Connection.Say("!repeat");
		Assert.Equal(new SentChat(Channel, "Repeat: off."), await server.Voice.Connection.NextChat());
		Assert.Equal(RepeatMode.Off, (await bot.State()).Player.Repeat);
	}

	[Fact]
	public async Task RepeatAllPutsWhatEndedToTheEnd()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		using (var repeat = await bot.Repeat("all"))
			Assert.Equal(RepeatMode.All, (await repeat.Read<NowPlaying>()).Repeat);
		audio.Progress(TimeSpan.FromSeconds(19));

		audio.End();
		await Starts(server, bot, NextTitle);

		Assert.Equal([ZooTitle], (await bot.State()).Queue.Select(item => item.Title));
	}

	[Fact]
	public async Task ShuffleKeepsEveryTrack()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		for (var i = 1; i <= 30; i++)
			await Queued(server, bot, $"https://youtu.be/track{i:00}", $"Track {i:00}");
		var before = (await bot.Queue()).Select(item => item.Id).ToList();

		server.Voice.Connection.Say("!shuffle");

		// One of 30! orders.
		var state = await bot.Has(state => !state.Queue.Select(item => item.Id).SequenceEqual(before), "in another order");
		Assert.Equal(before.Order(), state.Queue.Select(item => item.Id).Order());
		Assert.Equal(ZooTitle, (await bot.State()).Player.Current?.Title);
	}

	[Fact]
	public async Task ClearKeepsWhatPlays()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);

		using var response = await bot.DeletePath("queue");

		response.EnsureSuccessStatusCode();
		await Shows(bot, played: [], current: ZooTitle, queue: []);
	}

	[Fact]
	public async Task MoveTakesTheNumbersOfThePlaylist()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		await Queued(server, bot, Third, ThirdTitle);

		server.Voice.Connection.Say("!move 2 1");

		await Shows(bot, played: [], current: ZooTitle, queue: [ThirdTitle, NextTitle]);
	}

	[Fact]
	public async Task OrderRepeatAndWhatPlayedSurviveARestart()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		await Queued(server, bot, Third, ThirdTitle);
		using (await bot.Repeat("all"))
			connection.Say("!next");
		await Starts(server, bot, NextTitle);
		await Shows(bot, played: [ZooTitle], current: NextTitle, queue: [ThirdTitle, ZooTitle]);
		server.Dispose();

		var later = StartServer();

		var after = bot.On(later);
		await Shows(after, played: [ZooTitle], current: NextTitle, queue: [ThirdTitle, ZooTitle]);
		Assert.Equal(RepeatMode.All, (await after.State()).Player.Repeat);
	}

	[Fact]
	public async Task PagesHearOfTheWholePlaylist()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, NextTitle);
		await using var events = await EventClient.Connect(server);

		using var skipped = await bot.Player("skip", new { currentItemId = (await bot.State()).Player.Current!.Id });

		var change = await events.NextOf<PlaylistChanged>();
		Assert.Equal([ZooTitle], change.Played.Select(item => item.Title));
		Assert.Empty(change.Queue);
	}

	[Fact]
	public async Task SearchFromTheWebInterfaceShowsWhatItFinds()
	{
		var (server, bot) = await StartWithBot();
		server.Media.AddPlaylist("zoo", server.Media.Track(Zoo, ZooTitle, TimeSpan.FromSeconds(19)));

		using var response = await bot.Get("search?term=zoo");

		Assert.Equal([new SearchResult(ZooTitle, Zoo, TimeSpan.FromSeconds(19))], await response.Read<SearchResult[]>());
		Assert.Empty(await bot.Queue());
	}

	[Fact]
	public async Task UnknownPlacementIsRefused()
	{
		var (_, bot) = await StartWithBot();

		using var response = await bot.Enqueue(Zoo, "first");

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
	}

	/// <summary>Lets the audio of the track begin that the bot opened last.</summary>
	private static async Task Starts(InMemoryServer server, BotClient bot, string title)
	{
		await bot.Has(state => state.Player.Current?.Title == title && state.Player.State == PlayerState.Starting, $"starting {title}");
		var audio = server.Voice.Connection.FakeAudio;
		await Eventually.Until(() => Task.FromResult(audio.Current is not null));
		audio.Start();
		await bot.Has(state => state.Player.Current?.Title == title && state.Player.State == PlayerState.Playing, $"playing {title}");
	}

	private static Task Shows(BotClient bot, string[] played, string? current, string[] queue) =>
		bot.Has(
			state => state.Played.Select(item => item.Title).SequenceEqual(played) && state.Player.Current?.Title == current
				&& state.Queue.Select(item => item.Title).SequenceEqual(queue),
			$"with {string.Join(", ", played)} played, {current ?? "nothing"} playing, and {string.Join(", ", queue)} next");
}
