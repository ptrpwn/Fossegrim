using System.Net;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>The permission table: what TeamSpeak users may do in chat, and who is signed in to the web interface, in each chat control mode.</summary>
public sealed class ChatPermissionTests : PlayerTest
{
	private const string NotAllowed = "You are not allowed to do this.";
	private const string NotOwn = "You may only skip or remove what you asked for.";
	private const string NotInChannel = "Only users in the channel of the bot may do this.";
	private const string ControlOff = "The bot is controlled in the web interface only. In chat, !np, !this, !status, !playlist, !history and !help work.";
	private const string DjGroup = "6";

	private static readonly ChatTarget Channel = ChatTarget.Channel.Instance;

	/// <summary>A DJ by server group in mode "selected".</summary>
	private static readonly ChatSender Dora =
		new("8", "dora-unique-id=", "Dora") { ServerGroups = ["8", DjGroup], InChannelOfBot = true };

	/// <summary>A DJ by unique ID in mode "selected".</summary>
	private static readonly ChatSender Bob = new("10", "bob-unique-id=", "Bob") { ServerGroups = ["8"], InChannelOfBot = true };

	/// <summary>A Listener in mode "selected".</summary>
	private static readonly ChatSender Lena = new("9", "lena-unique-id=", "Lena") { ServerGroups = ["8"], InChannelOfBot = true };

	/// <summary>A user in another channel than the bot.</summary>
	private static readonly ChatSender Otto = new("11", "otto-unique-id=", "Otto") { ServerGroups = [DjGroup] };

	public static TheoryData<string> Controls =>
		["!pause", "!resume", "!play", "!stop", "!volume 40", "!previous", "!seek 1", "!repeat all", "!shuffle", "!clear", "!jump 1", "!move 1 1", "!come", "!home"];

	[Theory]
	[MemberData(nameof(Controls))]
	public async Task ListenersMayNotControlThePlayer(string command)
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say(command, Lena);

		Assert.Equal(new SentChat(Private(Lena), NotAllowed), await connection.NextChat());
		var player = (await bot.State()).Player;
		Assert.Equal(PlayerState.Playing, player.State);
		Assert.Equal(50, player.Volume);
	}

	[Theory]
	[InlineData("!pause", "Paused.")]
	[InlineData("!stop", "Stopped. !play goes on.")]
	[InlineData("!volume 40", "Volume: 40.")]
	[InlineData("!skip", "Skipped: Me at the zoo.")]
	public async Task MembersOfDjGroupsAndDjUsersControlThePlayer(string command, string answer)
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say(command, Dora);
		Assert.Equal(new SentChat(Channel, answer), await connection.NextChat());

		connection.Say("!volume 30", Bob);
		Assert.Equal(new SentChat(Channel, "Volume: 30."), await connection.NextChat());
	}

	[Fact]
	public async Task NicknamesDoNotCount()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!pause", Lena with { Nickname = "Bob" });

		Assert.Equal(new SentChat(Private(Lena), NotAllowed), await connection.NextChat());
	}

	[Fact]
	public async Task InModeEveryoneEveryUserIsADj()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!pause", Lena);

		Assert.Equal(new SentChat(Channel, "Paused."), await connection.NextChat());
	}

	[Fact]
	public async Task ListenersMayPlayAtFirst()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		server.Media.Add(Next, "Never Gonna Give You Up", TimeSpan.FromSeconds(213));

		connection.Say($"!play {Next}", Lena);

		Assert.Equal(new SentChat(Channel, "Added: Never Gonna Give You Up (3:\u206033), number 1 in the playlist"), await connection.NextChat());
	}

	/// <summary>Who may only add cannot push in front of what others asked for.</summary>
	[Theory]
	[InlineData("!play")]
	[InlineData("!playnext")]
	public async Task ListenersMayOnlyAddAtTheEnd(string command)
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		server.Media.Add(Next, "Never Gonna Give You Up");

		connection.Say($"{command} {Next}", Lena);

		Assert.Equal(new SentChat(Private(Lena), "You may only add to the playlist: !add <link or search>"), await connection.NextChat());
		Assert.Equal("Me at the zoo", (await bot.State()).Player.Current?.Title);
	}

	[Fact]
	public async Task OwnerCanForbidListenersToPlay()
	{
		var (server, bot) = await Selected(listenersMayPlay: false);
		var connection = server.Voice.Connection;
		server.Media.Add(Next, "Never Gonna Give You Up", TimeSpan.FromSeconds(213));

		connection.Say($"!play {Next}", Lena);
		Assert.Equal(new SentChat(Private(Lena), NotAllowed), await connection.NextChat());
		Assert.Empty(await bot.Queue());

		connection.Say($"!add {Next}", Dora);
		Assert.Equal(new SentChat(Channel, "Added: Never Gonna Give You Up (3:\u206033), number 1 in the playlist"), await connection.NextChat());
	}

	[Fact]
	public async Task ListenersSkipOnlyWhatTheyAskedFor()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!skip", Lena);
		Assert.Equal(new SentChat(Private(Lena), NotOwn), await connection.NextChat());
		Assert.Equal("Me at the zoo", (await bot.State()).Player.Current?.Title);

		await PlayedBy(server, bot, Lena, Next, "Never Gonna Give You Up");
		connection.Say("!skip", Lena);
		Assert.Equal(new SentChat(Channel, "Skipped: Never Gonna Give You Up."), await connection.NextChat());
	}

	[Fact]
	public async Task ListenersSkipSeveralTracksOnlyIfTheyAskedForAllOfThem()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await PlayedBy(server, bot, Lena, Next, "Never Gonna Give You Up");
		var others = await Queued(server, bot, Third, "Gangnam Style");
		await Queued(server, bot, Zoo, "Me at the zoo");

		connection.Say("!ffwd", Lena);

		Assert.Equal(new SentChat(Private(Lena), NotOwn), await connection.NextChat());
		var state = await bot.State();
		Assert.Equal("Never Gonna Give You Up", state.Player.Current?.Title);
		Assert.Equal(others, state.Queue[0].Id);
	}

	[Fact]
	public async Task ListenersRemoveOnlyWhatTheyAskedFor()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		var others = await Queued(server, bot, Next, "Never Gonna Give You Up");
		server.Media.Add(Third, "Gangnam Style", TimeSpan.FromSeconds(252));
		connection.Say($"!add {Third}", Lena);
		Assert.StartsWith("Added: Gangnam Style", (await connection.NextChat()).Text);

		connection.Say("!remove 1", Lena);
		Assert.Equal(new SentChat(Private(Lena), NotOwn), await connection.NextChat());

		connection.Say("!remove 2", Lena);
		Assert.Equal(new SentChat(Channel, "Removed: Gangnam Style."), await connection.NextChat());
		Assert.Equal([others], (await bot.Queue()).Select(item => item.Id));
	}

	[Fact]
	public async Task DjsSkipAndRemoveWhatOthersAskedFor()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");

		connection.Say("!remove 1", Dora);
		Assert.Equal(new SentChat(Channel, "Removed: Never Gonna Give You Up."), await connection.NextChat());

		connection.Say("!skip", Dora);
		Assert.Equal(new SentChat(Channel, "Skipped: Me at the zoo."), await connection.NextChat());
	}

	public static TheoryData<string> Queries => ["!np", "!this", "!status", "!playlist", "!history", "!help"];

	public static TheoryData<string> Commands =>
		[
			"!play https://youtu.be/dQw4w9WgXcQ", "!add https://youtu.be/dQw4w9WgXcQ", "!playnext https://youtu.be/dQw4w9WgXcQ",
			"!search zoo", "!skip", "!ffwd", "!previous", "!remove 1", "!pause", "!resume", "!stop", "!volume 40", "!seek 1",
			"!repeat all", "!shuffle", "!clear", "!jump 1", "!move 1 1", "!home",
		];

	[Theory]
	[MemberData(nameof(Commands))]
	public async Task InModeNobodyNothingButQueriesWorks(string command)
	{
		var (server, bot) = await StartWithBot();
		await bot.SetRoles("nobody", djGroups: [DjGroup], djUsers: [FakeVoiceConnection.Alice.UniqueId]);
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		var before = await bot.State();

		connection.Say(command);

		Assert.Equal(new SentChat(Private(FakeVoiceConnection.Alice), ControlOff), await connection.NextChat());
		var after = await bot.State();
		Assert.Equal(before.Player, after.Player);
		Assert.Equal(before.Queue, after.Queue);
	}

	[Theory]
	[MemberData(nameof(Queries))]
	public async Task InModeNobodyQueriesWork(string query)
	{
		var (server, bot) = await StartWithBot();
		await bot.SetRoles("nobody");
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say(query, Lena);

		Assert.DoesNotContain(ControlOff, (await connection.NextChat()).Text);
	}

	[Theory]
	[MemberData(nameof(Commands))]
	public async Task UsersOutsideTheChannelOfTheBotMayNotControlIt(string command)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		var before = await bot.State();

		connection.Say(command, Otto, isPrivate: true);

		Assert.Equal(new SentChat(Private(Otto), NotInChannel), await connection.NextChat());
		var after = await bot.State();
		Assert.Equal(before.Player, after.Player);
		Assert.Equal(before.Queue, after.Queue);
	}

	/// <summary>Commands that are wrong in themselves, whoever sends them.</summary>
	public static TheoryData<string> WrongCommands => ["!play", "!add", "!remove 9", "!remove first", "!volume loud", "!skip", "!seek soon", "!jump", "!move 1", "!repeat twice"];

	[Theory]
	[MemberData(nameof(WrongCommands))]
	public async Task OutsideTheChannelThatComesBeforeWhatIsWrongWithTheCommand(string command)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);

		connection.Say(command, Otto, isPrivate: true);

		Assert.Equal(new SentChat(Private(Otto), NotInChannel), await connection.NextChat());
	}

	[Theory]
	[MemberData(nameof(WrongCommands))]
	public async Task InModeNobodyThatComesBeforeWhatIsWrongWithTheCommand(string command)
	{
		var (server, bot) = await StartWithBot();
		await bot.SetRoles("nobody");
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);

		connection.Say(command);

		Assert.Equal(new SentChat(Private(FakeVoiceConnection.Alice), ControlOff), await connection.NextChat());
	}

	[Theory]
	[InlineData("!play")]
	[InlineData("!volume loud")]
	public async Task NotAllowedComesBeforeWhatIsWrongWithTheCommand(string command)
	{
		var (server, bot) = await Selected(listenersMayPlay: false);
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);

		connection.Say(command, Lena);

		Assert.Equal(new SentChat(Private(Lena), NotAllowed), await connection.NextChat());
	}

	[Theory]
	[MemberData(nameof(Queries))]
	public async Task QueriesWorkFromAnywhere(string query)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say(query, Otto, isPrivate: true);

		var answer = await connection.NextChat();
		Assert.Equal(Private(Otto), answer.Target);
		Assert.DoesNotContain(NotInChannel, answer.Text);
	}

	/// <summary>Who wants the bot to come is in another channel, also while it plays.</summary>
	[Theory]
	[InlineData("!come")]
	[InlineData("!join")]
	public async Task UsersElsewhereMayCallTheBotWhileItPlays(string command)
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say(command, Otto, isPrivate: true);
		connection.Say("!np", Otto, isPrivate: true);

		Assert.StartsWith("Now playing:", (await connection.NextChat()).Text);
		await Eventually.Until(() => Task.FromResult(connection.Joined), joined => joined is ["user 11"]);
		Assert.Equal(PlayerState.Playing, (await bot.State()).Player.State);
	}

	[Fact]
	public async Task UsersElsewhereWhoMayNotControlTheBotCannotCallIt()
	{
		var (server, bot) = await Selected();
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!come", Lena with { InChannelOfBot = false }, isPrivate: true);

		Assert.Equal(new SentChat(Private(Lena), NotAllowed), await connection.NextChat());
		Assert.Empty(connection.Joined);
	}

	[Fact]
	public async Task WithoutChannelOnlyUsersElsewhereControlTheBot()
	{
		var (server, bot) = await StartWithBot();
		await bot.SetRoles(channelOnly: false);
		var connection = server.Voice.Connection;
		await Playing(server, bot);

		connection.Say("!pause", Otto, isPrivate: true);

		Assert.Equal(new SentChat(Private(Otto), "Paused."), await connection.NextChat());
	}

	[Theory]
	[InlineData("!connect")]
	[InlineData("!disconnect")]
	[InlineData("!settings")]
	[InlineData("!roles")]
	[InlineData("!shutdown")]
	public async Task AdminLikeCommandsAreIgnored(string command)
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);

		connection.Say(command);
		connection.Say("!np");

		Assert.Equal(new SentChat(Channel, "Nothing is playing."), await connection.NextChat());
		Assert.Equal(Contracts.ConnectionState.Connected, (await bot.State()).Connection.State);
	}

	[Fact]
	public async Task WebInterfaceControlsTheBotInEveryMode()
	{
		var (server, bot) = await StartWithBot();
		await bot.SetRoles("nobody", listenersMayPlay: false);

		var current = await Playing(server, bot);
		var queued = await Queued(server, bot, Next, "Never Gonna Give You Up");
		using (var removed = await bot.Remove(queued))
			Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
		foreach (var action in new[] { "pause", "resume" })
			using (var response = await bot.Player(action))
				response.EnsureSuccessStatusCode();
		using (var volume = await bot.Volume(30))
			volume.EnsureSuccessStatusCode();
		using (var skipped = await bot.Player("skip", new { currentItemId = current }))
			skipped.EnsureSuccessStatusCode();
		await bot.Plays(PlayerState.Idle);
		using var disconnected = await bot.Disconnect();
		disconnected.EnsureSuccessStatusCode();
	}

	/// <summary>A bot whose DJs are those in <see cref="DjGroup"/> and <see cref="Bob"/>.</summary>
	private async Task<(InMemoryServer Server, BotClient Bot)> Selected(bool listenersMayPlay = true)
	{
		var (server, bot) = await StartWithBot();
		await bot.SetRoles("selected", djGroups: [DjGroup], djUsers: [Bob.UniqueId], listenersMayPlay: listenersMayPlay);
		return (server, bot);
	}

	/// <summary>The user asks for the link in chat and the bot plays it after what plays now, which is skipped in the web interface.</summary>
	private static async Task PlayedBy(InMemoryServer server, BotClient bot, ChatSender user, string link, string title)
	{
		var connection = server.Voice.Connection;
		server.Media.Add(link, title, TimeSpan.FromSeconds(213));
		connection.Say($"!add {link}", user);
		Assert.StartsWith($"Added: {title}", (await connection.NextChat()).Text);
		var current = (await bot.State()).Player.Current!.Id;
		using (var skipped = await bot.Player("skip", new { currentItemId = current }))
			skipped.EnsureSuccessStatusCode();
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();
		Assert.StartsWith("Now playing:", (await connection.NextChat()).Text);
		Assert.Equal(title, await connection.NextDescription());
	}

	private static ChatTarget.User Private(ChatSender sender) => new(sender.ClientId);
}
