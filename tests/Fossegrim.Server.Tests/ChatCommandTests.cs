using Fossegrim.Core.Bots;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>The chat commands of TeamSpeak users, and what the bot answers where.</summary>
public sealed class ChatCommandTests : PlayerTest
{
	private static readonly ChatTarget Channel = ChatTarget.Channel.Instance;
	private static readonly ChatTarget Alice = new ChatTarget.User("7");

	[Fact]
	public async Task PauseAndResumeAreConfirmedWhereTheyCameFrom()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!pause");

		Assert.Equal(new SentChat(Channel, "Paused."), await connection.NextChat());
		await bot.Plays(PlayerState.Paused);
		Assert.True(connection.FakeAudio.Paused);

		connection.Say("!resume", isPrivate: true);

		Assert.Equal(new SentChat(Alice, "Resumed."), await connection.NextChat());
		await bot.Plays(PlayerState.Playing);
		Assert.False(connection.FakeAudio.Paused);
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

		Assert.Equal(
			[new SentChat(Channel, "Skipped: Me at the zoo."), new SentChat(new ChatTarget.User("8"), "That track is not playing any more.")],
			(await Task.WhenAll(connection.NextChat(), connection.NextChat())).OrderBy(chat => chat.Text));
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
	public async Task StopIsConfirmedWhereItCameFrom()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!stop", isPrivate: true);

		Assert.Equal(new SentChat(Alice, "Stopped. !play goes on."), await connection.NextChat());
		await bot.Plays(PlayerState.Idle);
	}

	[Fact]
	public async Task VolumeIsConfirmedWhereItCameFrom()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!volume 40");

		Assert.Equal(new SentChat(Channel, "Volume: 40."), await connection.NextChat());
		Assert.Equal(40, (await bot.State()).Player.Volume);
		Assert.Equal(40, connection.FakeAudio.Volume);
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
	[InlineData("!volume", 50)]
	[InlineData("!vol +15", 65)]
	[InlineData("!v -5", 45)]
	[InlineData("!volume up", 60)]
	[InlineData("!volume down", 40)]
	[InlineData("!volume 70%", 70)]
	[InlineData("!volume +90", 100)]
	[InlineData("!volume -90", 0)]
	public async Task VolumeCanBeAskedForAndChangedByAnAmount(string message, int volume)
	{
		var (server, bot) = await StartWithBot();

		server.Voice.Connection.Say(message);

		Assert.Equal(new SentChat(Channel, $"Volume: {volume}."), await server.Voice.Connection.NextChat());
		Assert.Equal(volume, (await bot.State()).Player.Volume);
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

		Assert.Equal(new SentChat(Channel, "Removed: Gangnam Style."), await connection.NextChat());
		var state = await bot.State();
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

	[Fact]
	public async Task HelpListsTheCommandsPrivately()
	{
		var (server, _) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!help");

		var answer = await connection.NextChat();
		Assert.Equal(Alice, answer.Target);
		Assert.All(
			["!play", "!add", "!playlist", "!next", "!previous", "!np", "!remove", "!pause", "!resume", "!stop", "!volume", "!help"],
			command => Assert.Contains(command, answer.Text));
		Assert.InRange(answer.Text.Length, 1, 1024);
	}

	[Fact]
	public async Task OwnerCanTurnTheNowPlayingMessageOff()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);
		var connection = server.Voice.Connection;
		(await owner.Put("/api/v1/server/settings", new { nowPlayingMessage = new { enabled = false } })).EnsureSuccessStatusCode();
		server.Media.Add(Zoo, "Me at the zoo");
		await ConnectSuccessfully(server, bot);

		using var response = await bot.Enqueue(Zoo);
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();

		// The description is set after the message would have been sent.
		Assert.Equal("Me at the zoo", await connection.NextDescription());
		Assert.Empty(connection.SentChats);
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

		Assert.Equal(new SentChat(Channel, $"Going on at 0:\u2060{seconds:00}."), await connection.NextChat());
		Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.IsType<FakeAudioSource>(await connection.FakeAudio.NextPlayed()).Start);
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

		Assert.Equal("Added: Never Gonna Give You Up, number 1 in the playlist", (await connection.NextChat()).Text);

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
