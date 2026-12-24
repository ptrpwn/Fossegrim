using Fossegrim.Core.Bots;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>The chat commands of TeamSpeak users, and what the bot answers where.</summary>
public sealed class ChatCommandTests : PlayerTest
{
	private static readonly ChatTarget Channel = ChatTarget.Channel.Instance;
	private static readonly ChatTarget Alice = new ChatTarget.User("7");

	[Fact]
	public async Task PauseAndResumeWorkWithoutAWord()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!pause");

		await bot.Plays(PlayerState.Paused);
		Assert.True(connection.FakeAudio.Paused);

		connection.Say("!resume", isPrivate: true);

		await bot.Plays(PlayerState.Playing);
		Assert.False(connection.FakeAudio.Paused);
		await WroteNothing(server);
	}

	[Fact]
	public async Task TwoSkipsAtOnceSkipOneTrack()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		var third = await Queued(server, bot, Third, "Gangnam Style");
		var bob = new ChatSender("8", "bob-unique-id=", "Bob") { InChannelOfBot = true };
		// Both arrive while the bot is busy with something else.
		using var hold = server.BotEvents.Hold = new ManualResetEventSlim();
		var busy = bot.Player("pause");
		await server.BotEvents.Held;

		connection.Say("!skip");
		connection.Say("!skip", bob);
		hold.Set();
		(await busy).Dispose();

		Assert.Equal(new SentChat(new ChatTarget.User("8"), "That track is not playing any more."), await connection.NextChat());
		var state = await bot.State();
		Assert.Equal("Never Gonna Give You Up", state.Player.Current?.Title);
		Assert.Equal([third], state.Queue.Select(item => item.Id));
	}

	[Theory]
	[InlineData("!play")]
	[InlineData("!play   ")]
	public async Task PlayWithoutAnythingToPlaySaysSoPrivately(string message)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say(message);

		Assert.Equal(new SentChat(Alice, "The playlist is empty. Add something: !add <link or search>"), await connection.NextChat());
		Assert.Empty(await bot.Queue());
		Assert.Empty(server.Media.Resolved);
	}

	[Fact]
	public async Task SkipWhenNothingPlaysAndNothingFollowsIsAnsweredPrivately()
	{
		var (server, _) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!skip");

		Assert.Equal(new SentChat(Alice, "The playlist is empty. Add something: !add <link or search>"), await connection.NextChat());
	}

	[Fact]
	public async Task StopWorksWithoutAWord()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!stop", isPrivate: true);

		await bot.Plays(PlayerState.Idle);
		await WroteNothing(server);
	}

	[Fact]
	public async Task VolumeIsSetWithoutAWordAndToldWhenAsked()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!volume 40");

		await bot.Has(state => state.Player.Volume == 40, "at volume 40");
		Assert.Equal(40, connection.FakeAudio.Volume);
		await WroteNothing(server);

		connection.Say("!volume");

		Assert.Equal(new SentChat(Channel, "Volume: 40."), await connection.NextChat());
	}

	[Theory]
	[InlineData("!volume loud")]
	[InlineData("!volume 101")]
	[InlineData("!volume 4.5")]
	public async Task VolumeOutsideOfZeroTo100IsAnsweredPrivately(string message)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say(message);

		Assert.Equal(new SentChat(Alice, "The volume goes from 0 to 100."), await connection.NextChat());
		Assert.Equal(50, (await bot.State()).Player.Volume);
	}

	[Theory]
	[InlineData("!vol +15", 65)]
	[InlineData("!v -5", 45)]
	[InlineData("!volume up", 60)]
	[InlineData("!volume down", 40)]
	[InlineData("!volume 70%", 70)]
	[InlineData("!volume +90", 100)]
	[InlineData("!volume -90", 0)]
	public async Task VolumeCanBeChangedByAnAmount(string message, int volume)
	{
		var (server, bot) = await StartWithBot();

		server.Voice.Connection.Say(message);

		await bot.Has(state => state.Player.Volume == volume, $"at volume {volume}");
	}

	[Fact]
	public async Task RemoveTakesTheNumberOfTheQueue()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");
		await Queued(server, bot, Third, "Gangnam Style");

		connection.Say("!remove 2");

		var state = await bot.Has(state => state.Queue.Count == 1, "without the second one");
		await WroteNothing(server);
		Assert.Equal("Me at the zoo", state.Player.Current?.Title);
		Assert.Equal([second], state.Queue.Select(item => item.Id));
	}

	[Theory]
	[InlineData("!remove", "!remove 3 takes number 3 out of the playlist. !playlist shows the numbers.")]
	[InlineData("!remove first", "!remove 3 takes number 3 out of the playlist. !playlist shows the numbers.")]
	[InlineData("!remove 0", "There is no such number in the playlist. !playlist shows the numbers.")]
	[InlineData("!remove 2", "There is no such number in the playlist. !playlist shows the numbers.")]
	public async Task RemoveOfANumberThatIsNotQueuedIsAnsweredPrivately(string message, string expected)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Queued(server, bot, Zoo, "Me at the zoo");

		connection.Say(message);

		Assert.Equal(new SentChat(Alice, expected), await connection.NextChat());
		Assert.Single(await bot.Queue());
	}

	[Fact]
	public async Task PlaylistShowsTenItemsPerPageInTheChannel()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		for (var i = 1; i <= 12; i++)
			await Queued(server, bot, $"https://youtu.be/track{i:00}", $"Track {i}");

		connection.Say("!playlist");

		var answer = await connection.NextChat();
		Assert.Equal(Channel, answer.Target);
		Assert.Equal(
			string.Join('\n', [
				"Nothing is playing.",
				"Next (12):",
				.. Enumerable.Range(1, 10).Select(i => $"{i}. Track {i} (3:\u206033), requested by Web"),
				"More: !playlist 2 (of 2)",
			]),
			answer.Text);

		connection.Say("!playlist 2");

		Assert.Equal(
			string.Join('\n', [
				"Nothing is playing.",
				"Next (12):",
				.. Enumerable.Range(11, 2).Select(i => $"{i}. Track {i} (3:\u206033), requested by Web"),
			]),
			(await connection.NextChat()).Text);
	}

	[Fact]
	public async Task QueueOfLongTitlesFitsIntoOneMessage()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		for (var i = 1; i <= 10; i++)
			await Queued(server, bot, $"https://youtu.be/track{i:00}", $"Track {i} " + new string('x', 200));

		connection.Say("!queue");

		var text = (await connection.NextChat()).Text;
		Assert.InRange(text.Length, 900, 1024);
		Assert.All(Enumerable.Range(1, 10), i => Assert.Contains($"\n{i}. Track {i} x", text));
	}

	[Fact]
	public async Task PlaylistAnswersWhereItWasAsked()
	{
		const string empty = "The playlist is empty. Add something: !add <link or search>";
		var (server, _) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!queue");
		Assert.Equal(new SentChat(Channel, empty), await connection.NextChat());

		connection.Say("!queue", isPrivate: true);
		Assert.Equal(new SentChat(Alice, empty), await connection.NextChat());
	}

	[Fact]
	public async Task NowPlayingIsAnsweredWhereItWasAsked()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!np");
		connection.Say("!NP", isPrivate: true);

		const string Text = $"Now playing: Me at the zoo (0:\u206019), requested by Web: {Zoo}";
		Assert.Equal(new SentChat(Channel, Text), await connection.NextChat());
		Assert.Equal(new SentChat(Alice, Text), await connection.NextChat());
	}

	[Fact]
	public async Task NowPlayingTellsWhenNothingPlays()
	{
		var (server, _) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!np");

		Assert.Equal(new SentChat(Channel, "Nothing is playing."), await connection.NextChat());
	}

	/// <summary>The songs of whole albums are called like the song alone; YouTube tells the artist only with the stream.</summary>
	[Theory]
	[InlineData("!this")]
	[InlineData("!current")]
	public async Task ThisTellsArtistTitleAndLinkWhereItWasAsked(string message)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		server.Media.Performs(Zoo, "Nas");
		await Playing(server, bot, Zoo, "N.Y. State of Mind");

		connection.Say(message);
		connection.Say(message, isPrivate: true);

		const string Text = $"Nas - N.Y. State of Mind ([URL]{Zoo}[/URL])";
		Assert.Equal(new SentChat(Channel, Text), await connection.NextChat());
		Assert.Equal(new SentChat(Alice, Text), await connection.NextChat());
	}

	[Fact]
	public async Task ArtistStaysWithTheTrack()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		server.Media.Performs(Zoo, "Nas");
		await Playing(server, bot, Zoo, "N.Y. State of Mind");
		using (await bot.Player("pause"))
		{
		}

		connection.Say("!this");
		Assert.Equal(new SentChat(Channel, $"Nas - N.Y. State of Mind ([URL]{Zoo}[/URL])"), await connection.NextChat());

		// The next one names its artist itself.
		await Queued(server, bot, Next, "Rick Astley - Never Gonna Give You Up");
		connection.Say("!next");
		await bot.Has(state => state.Queue.Count == 0, "with the next one");
		connection.Say("!this");
		Assert.Equal(new SentChat(Channel, $"Rick Astley - Never Gonna Give You Up ([URL]{Next}[/URL])"), await connection.NextChat());
	}

	/// <summary>Getting the stream takes seconds. A link to one track has told the artist before.</summary>
	[Fact]
	public async Task ArtistIsKnownWhileTheTrackIsBeingPrepared()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);
		server.Media.AddPlaylist(Zoo, server.Media.Track(Zoo, "N.Y. State of Mind") with { Artist = "Nas" });
		var stream = server.Media.HoldStream(Zoo);
		using (await bot.Enqueue(Zoo))
			await stream.Asked;

		connection.Say("!this");

		Assert.Equal(new SentChat(Channel, $"Nas - N.Y. State of Mind ([URL]{Zoo}[/URL])"), await connection.NextChat());
	}

	[Fact]
	public async Task ThisTellsWhenNothingPlays()
	{
		var (server, _) = await StartWithBot();

		server.Voice.Connection.Say("!this");

		Assert.Equal(new SentChat(Channel, "Nothing is playing."), await server.Voice.Connection.NextChat());
	}

	[Fact]
	public async Task StatusTellsHowTheBotIsDoing()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		Clock.Advance(TimeSpan.FromMinutes(5));
		await ConnectSuccessfully(server, bot);
		server.Media.Performs(Zoo, "Nas");
		await Playing(server, bot, Zoo, "N.Y. State of Mind");
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		connection.FakeAudio.Progress(TimeSpan.FromSeconds(12));
		await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(12), "at 12 seconds");
		Clock.Advance(TimeSpan.FromMinutes(62));
		connection.Ping = TimeSpan.FromMilliseconds(20.6);
		var version = (await server.Status()).Version;

		connection.Say("!status");

		Assert.Equal(
			new SentChat(Channel,
				$"Fossegrim {version}, running for 1 h 7 min\n"
				+ "Connected for 1 h 2 min, ping 21 ms\n"
				+ "Now playing: Nas - N.Y. State of Mind (0:\u206012 of 0:\u206019), requested by Web\n"
				+ "Next:\n"
				+ "1. Never Gonna Give You Up (3:\u206033), requested by Web\n"
				+ "Volume: 50. Repeat: off."),
			await connection.NextChat());
	}

	[Theory]
	[InlineData(3, "")]
	[InlineData(4, "1 more song\n")]
	[InlineData(5, "2 more songs\n")]
	public async Task StatusShowsTheNextThreeTracksAndHowManyFollow(int queued, string more)
	{
		const string list = "https://www.youtube.com/playlist?list=PL1";
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		server.Media.AddPlaylist(list, [.. Enumerable.Range(1, queued).Select(number =>
			server.Media.Track($"https://youtu.be/{number}", $"Track {number}", TimeSpan.FromSeconds(60)) with { Artist = number == 2 ? "Nas" : null })]);
		using (await bot.Enqueue(list))
			await bot.Has(state => state.Queue.Count == queued, "with the playlist");

		server.Voice.Connection.Say("!status");

		Assert.EndsWith(
			"requested by Web\nNext:\n"
			+ "1. Track 1 (1:\u206000), requested by Web\n"
			+ "2. Nas - Track 2 (1:\u206000), requested by Web\n"
			+ "3. Track 3 (1:\u206000), requested by Web\n"
			+ more
			+ "Volume: 50. Repeat: off.",
			(await server.Voice.Connection.NextChat()).Text);
	}

	[Fact]
	public async Task StatusTellsWhenNothingPlays()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);

		server.Voice.Connection.Say("!status", isPrivate: true);

		var answer = await server.Voice.Connection.NextChat();
		Assert.Equal(Alice, answer.Target);
		Assert.EndsWith("\nConnected for 0 s\nNothing is playing.\nPlaylist: nothing more\nVolume: 50. Repeat: off.", answer.Text);
	}

	[Theory]
	[InlineData("!fwd", "Never Gonna Give You Up", 1)]
	[InlineData("!next 1", "Never Gonna Give You Up", 1)]
	[InlineData("!next 2", "Gangnam Style", 0)]
	[InlineData("!ffwd", "Gangnam Style", 0)]
	public async Task NextGoesOnByAsManyTracksAsAsked(string message, string title, int left)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		await Queued(server, bot, Third, "Gangnam Style");

		connection.Say(message);

		await bot.Has(state => state.Player.Current?.Title == title && state.Queue.Count == left, $"going on with {title}");
		await WroteNothing(server);
		// What was skipped counts as played: one can go back to the track right before.
		using (await bot.Player("previous"))
			Assert.Equal(left == 1 ? "Me at the zoo" : "Never Gonna Give You Up", (await bot.State()).Player.Current?.Title);
	}

	[Fact]
	public async Task NextKeepsTheOrderWhileEverythingRepeats()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		await Queued(server, bot, Third, "Gangnam Style");
		using (await bot.Repeat("all"))
		{
		}

		server.Voice.Connection.Say("!ffwd");

		var state = await bot.Has(state => state.Player.Current?.Title == "Gangnam Style", "going on with the third one");
		Assert.Equal(["Me at the zoo", "Never Gonna Give You Up"], state.Queue.Select(item => item.Title));
	}

	[Theory]
	[InlineData("!ffwd", "There is no such number in the playlist. !playlist shows the numbers.")]
	[InlineData("!next 0", "!next plays the next track of the playlist. !next 3 goes on by three tracks.")]
	public async Task NextThatGoesNowhereChangesNothing(string message, string answer)
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");

		server.Voice.Connection.Say(message);

		Assert.Equal(new SentChat(Alice, answer), await server.Voice.Connection.NextChat());
		var state = await bot.State();
		Assert.Equal("Me at the zoo", state.Player.Current?.Title);
		Assert.Equal([next], state.Queue.Select(item => item.Id));
	}

	[Fact]
	public async Task HelpListsTheCommandsPrivately()
	{
		var (server, _) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!help");

		var answer = await connection.NextChat();
		Assert.Equal(Alice, answer.Target);
		Assert.All(
			["!play", "!add", "!playlist", "!next", "!ffwd", "!previous", "!np", "!this", "!status", "!remove", "!pause", "!resume", "!stop", "!volume", "!help"],
			command => Assert.Contains(command, answer.Text));
		Assert.InRange(answer.Text.Length, 1, 1024);
	}

	[Fact]
	public async Task NewTracksAreWrittenIntoTheChannelOnlyWhenThatIsTurnedOn()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		// This takes the description, which is set after the message would have been sent.
		await Playing(server, bot);
		Assert.Empty(connection.SentChats);

		await AnnounceTracks(server);
		using (await bot.Player("stop"))
			Assert.Equal("", await connection.NextDescription());
		await Playing(server, bot, Next, "Never Gonna Give You Up");
		Assert.Equal([new SentChat(Channel, "Now playing: Never Gonna Give You Up, requested by Web")], connection.SentChats);
	}

	[Theory]
	[InlineData("!help add", "!add <YouTube link or search> adds it")]
	[InlineData("!help !skip", "!next plays the next track")]
	[InlineData("!add", "!add <YouTube link or search> adds it")]
	[InlineData("!playnext", "!playnext <YouTube link or search> plays it after")]
	[InlineData("!search", "!search <words> shows")]
	[InlineData("!seek soon", "!seek 1:30 goes to")]
	[InlineData("!seek 1:75", "!seek 1:30 goes to")]
	[InlineData("!jump", "!jump 3 plays")]
	[InlineData("!move 5", "!move 5 1 makes")]
	[InlineData("!repeat twice", "!repeat one repeats")]
	public async Task CommandIsExplainedPrivately(string message, string start)
	{
		var (server, _) = await StartWithBot();

		server.Voice.Connection.Say(message);

		var answer = await server.Voice.Connection.NextChat();
		Assert.Equal(Alice, answer.Target);
		Assert.StartsWith(start, answer.Text);
	}

	[Theory]
	[InlineData("!seek 10", 10)]
	[InlineData("!seek 0:15", 15)]
	[InlineData("!seek +5", 12)]
	[InlineData("!seek -5", 2)]
	[InlineData("!seek -0:30", 0)]
	public async Task SeekGoesToAPositionOrByAnAmount(string message, int seconds)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		connection.FakeAudio.Progress(TimeSpan.FromSeconds(7));
		await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(7), "at 0:07");

		connection.Say(message);

		Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.IsType<FakeAudioSource>(await connection.FakeAudio.NextPlayed()).Start);
		await WroteNothing(server);
	}

	/// <summary>Also when it is longer than time has been measured.</summary>
	[Theory]
	[InlineData("!seek 9:00:00")]
	[InlineData("!seek 2147483647")]
	[InlineData("!seek 2147483647:59:59")]
	public async Task PositionBeyondTheEndIsAnswered(string message)
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);

		server.Voice.Connection.Say(message);

		Assert.Equal("The track has no such position.", (await server.Voice.Connection.NextChat()).Text);
	}

	[Fact]
	public async Task GoingOnByMoreThanAnyTrackLastsGoesToTheEnd()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");

		server.Voice.Connection.Say("!seek +2147483647:59:59");

		await bot.Has(state => state.Player.Current?.Id == next, "the next track");
	}

	[Fact]
	public async Task SearchResultIsChosenByItsNumber()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		server.Media.AddPlaylist("never gonna", server.Media.Track(Zoo, "Me at the zoo", TimeSpan.FromSeconds(19)), server.Media.Track(Next, "Never Gonna Give You Up"));
		server.Media.Add(Zoo, "Me at the zoo", TimeSpan.FromSeconds(19));
		server.Media.Add(Next, "Never Gonna Give You Up");

		connection.Say("!search never gonna");

		Assert.Equal(
			new SentChat(Alice, "Found this. Choose with !play 2 or !add 2:\n1. Me at the zoo (0:\u206019)\n2. Never Gonna Give You Up"),
			await connection.NextChat());
		Assert.Empty(await bot.Queue());

		connection.Say("!add 2");

		// Who chose it knows what it is.
		await bot.Has(state => state.Queue is [{ Title: "Never Gonna Give You Up" }], "with the second one");
		await WroteNothing(server);

		// After a while it is the number in the playlist again.
		Clock.Advance(TimeSpan.FromMinutes(10));
		connection.Say("!add 1");
		Assert.StartsWith("Cannot play 1:", (await connection.NextChat()).Text);
	}

	[Fact]
	public async Task ComeAndHomeMoveTheBot()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);
		using (var changed = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", channel = "Lobby" }))
			changed.EnsureSuccessStatusCode();

		connection.Say("!come", FakeVoiceConnection.Alice with { InChannelOfBot = false }, isPrivate: true);
		await Eventually.Until(() => Task.FromResult(connection.Joined), joined => joined.Count == 1);
		connection.Say("!home");
		await Eventually.Until(() => Task.FromResult(connection.Joined), joined => joined.Count == 2);

		Assert.Equal(["user 7", "Lobby"], connection.Joined);
	}

	[Fact]
	public async Task ComeSaysWhenTheBotIsThereAlready()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);

		server.Voice.Connection.Say("!come");

		Assert.Equal(new SentChat(Channel, "I am already in your channel."), await server.Voice.Connection.NextChat());
	}

	[Fact]
	public async Task ChannelTheBotCannotJoinIsSaidPrivately()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);
		connection.JoinProblem = "insufficient client permissions";

		connection.Say("!come");

		Assert.Equal(new SentChat(Alice, "I cannot join that channel."), await connection.NextChat());
	}
}
