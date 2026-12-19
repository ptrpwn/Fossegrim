using System.Threading.Channels;
using Fossegrim.Core.Bots;
using TSLib.Commands;
using TSLib.Testing;

namespace Fossegrim.TeamSpeak.Tests;

/// <summary>Chat and description of the bot, against a fake server.</summary>
public sealed class TeamSpeakChatTests : IAsyncDisposable
{
	private static readonly Secret Identity = new TeamSpeakIdentities().Create();

	private readonly FakeTeamSpeakServer server = FakeTeamSpeakServer.Start();
	private readonly RecordingLoggers log = new();
	private readonly IVoiceConnection connection;
	private readonly Channel<ChatMessage> messages = Channel.CreateUnbounded<ChatMessage>();

	public TeamSpeakChatTests()
	{
		connection = new TeamSpeakConnectionFactory(log, TimeProvider.System).Create();
		connection.MessageReceived += message => messages.Writer.TryWrite(message);
	}

	[Fact]
	public async Task MessagesInTheChannelAndToTheBotAreReceived()
	{
		await Connect();

		server.Send(TextMessage(2, "!play https://youtu.be/x", 5, "Alice", "alice="));
		server.Send(TextMessage(1, "hello bot", 6, "Bob", "bob="));

		Assert.Equal(
			new ChatMessage(new ChatSender("5", "alice=", "Alice") { InChannelOfBot = true }, false, "!play https://youtu.be/x"),
			await NextMessage());
		// The server did not tell where Bob is.
		Assert.Equal(new ChatMessage(new ChatSender("6", "bob=", "Bob"), true, "hello bot"), await NextMessage());
	}

	[Fact]
	public async Task SendersComeWithTheirServerGroupsAndWhetherTheyAreInTheChannelOfTheBot()
	{
		server.Channels = [new(1, 0, "Default Channel", IsDefault: true), new(2, 0, "Elsewhere")];
		await Connect();
		server.Send(EnterView(5, "Alice", "alice=", channel: 1, "6,8"));
		server.Send(EnterView(6, "Bob", "bob=", channel: 2, "8"));

		server.Send(TextMessage(1, "!pause", 5, "Alice", "alice="));
		server.Send(TextMessage(1, "!skip", 6, "Bob", "bob="));

		var alice = (await NextMessage()).Sender;
		Assert.Equal(["6", "8"], alice.ServerGroups.Order());
		Assert.True(alice.InChannelOfBot);
		var bob = (await NextMessage()).Sender;
		Assert.Equal(["8"], bob.ServerGroups);
		Assert.False(bob.InChannelOfBot);
	}

	[Fact]
	public async Task OwnMessagesAndServerMessagesAreIgnored()
	{
		await Connect();

		server.Send(TextMessage(2, "own", FakeTeamSpeakServer.ClientId, "Music", "music="));
		server.Send(TextMessage(3, "server wide", 5, "Alice", "alice="));
		server.Send(TextMessage(1, "last", 5, "Alice", "alice="));

		Assert.Equal("last", (await NextMessage()).Text);
	}

	[Theory]
	[InlineData("!play [URL]https://youtu.be/x[/URL]", "!play https://youtu.be/x")]
	[InlineData("!play [url=https://youtu.be/x]Song[/url]", "!play https://youtu.be/x")]
	[InlineData("!play [URL]https://youtu.be/x[/URL] [URL]https://youtu.be/y[/URL]", "!play https://youtu.be/x https://youtu.be/y")]
	public async Task LinksArriveWithoutTheirMarkup(string sent, string received)
	{
		await Connect();

		server.Send(TextMessage(2, sent, 5, "Alice", "alice="));

		Assert.Equal(received, (await NextMessage()).Text);
	}

	[Fact]
	public async Task ServerGroupsForUsersAreListedInTheOrderOfTheServer()
	{
		await Connect();

		server.Send(ServerGroup(1, "Guest Server Query", type: 2, sortId: 0));
		server.Send(ServerGroup(2, "Admin Template", type: 0, sortId: 0));
		server.Send(ServerGroup(8, "Guest", type: 1, sortId: 30));
		server.Send(ServerGroup(6, "Server Admin", type: 1, sortId: 10));

		var groups = await Eventually(async () =>
			await connection.ServerGroupsAsync(TestContext.Current.CancellationToken) is { Count: 2 } listed ? listed : null);
		Assert.Equal([new("6", "Server Admin"), new ServerGroup("8", "Guest")], groups);
	}

	[Fact]
	public async Task OnlineUsersAreListedByNicknameWithoutTheBotAndServerQueries()
	{
		await Connect();

		server.Send(EnterView(5, "bob", "bob=", channel: 1, "8"));
		server.Send(EnterView(6, "Alice", "alice=", channel: 1, "8"));
		server.Send(EnterView(7, "Alice on her phone", "alice=", channel: 1, "8"));
		server.Send(EnterView(8, "serveradmin", "serveradmin", channel: 1, "2", clientType: 1));
		server.Send(EnterView(FakeTeamSpeakServer.ClientId, "Music", "music=", channel: 1, "8"));
		server.Send(EnterView(9, "Carol", "carol=", channel: 1, "8"));

		var users = await Eventually(async () =>
			await connection.OnlineUsersAsync(TestContext.Current.CancellationToken) is { Count: 3 } listed ? listed : null);
		Assert.Equal([new("alice=", "Alice"), new("bob=", "bob"), new VoiceUser("carol=", "Carol")], users);
	}

	[Fact]
	public async Task NoOnlineUsersAreKnownWhileNotConnected() =>
		Assert.Empty(await connection.OnlineUsersAsync(TestContext.Current.CancellationToken));

	[Fact]
	public async Task NoServerGroupsAreKnownWhileNotConnected() =>
		Assert.Empty(await connection.ServerGroupsAsync(TestContext.Current.CancellationToken));

	[Fact]
	public async Task BotWritesIntoItsChannelAndToSingleUsers()
	{
		await Connect();

		await connection.SendChatAsync(ChatTarget.Channel.Instance, "Now playing: x", TestContext.Current.CancellationToken);
		await connection.SendChatAsync(new ChatTarget.User("5"), "Only YouTube links", TestContext.Current.CancellationToken);

		var sent = server.Commands.Where(command => command.StartsWith("sendtextmessage ", StringComparison.Ordinal)).ToList();
		Assert.Contains(@"targetmode=2", sent[0]);
		Assert.Contains(@"msg=Now\splaying:\sx", sent[0]);
		Assert.Contains("targetmode=1", sent[1]);
		Assert.Contains("target=5", sent[1]);
	}

	[Fact]
	public async Task LongMessageIsCutToWhatTheServerTakes()
	{
		await Connect();

		await connection.SendChatAsync(ChatTarget.Channel.Instance, new string('a', 2000), TestContext.Current.CancellationToken);

		var sent = await server.Received("sendtextmessage", TestContext.Current.CancellationToken);
		Assert.Contains($"msg={new string('a', 1024)} ", sent + " ");
		Assert.DoesNotContain(new string('a', 1025), sent);
	}

	[Fact]
	public async Task DescriptionIsSetAndCut()
	{
		await Connect();

		await connection.SetDescriptionAsync("Me at the zoo " + new string('z', 300), TestContext.Current.CancellationToken);

		var edit = await server.Received("clientedit", TestContext.Current.CancellationToken);
		Assert.Contains($"clid={FakeTeamSpeakServer.ClientId}", edit);
		Assert.Contains(TsString.Escape("Me at the zoo " + new string('z', 186)) + " ", edit + " ");
	}

	[Fact]
	public async Task RefusedDescriptionIsLoggedOncePerConnection()
	{
		server.Permissions = ["b_client_modify_own_description"];
		server.Refused = new HashSet<string> { "clientedit" };
		await Connect();

		for (var track = 0; track < 3; track++)
			await Assert.ThrowsAsync<VoiceConnectionException>(() =>
				connection.SetDescriptionAsync($"Track {track}", TestContext.Current.CancellationToken));

		Assert.Contains("insufficient client permissions (b_client_modify_own_description is missing)",
			Assert.Single(DescriptionWarnings()));

		// The fake server takes one connection only; another one is the next connection as well.
		await using var next = FakeTeamSpeakServer.Start();
		next.Refused = new HashSet<string> { "clientedit" };
		await connection.DisconnectAsync(TestContext.Current.CancellationToken);
		await Connect(next);
		await Assert.ThrowsAsync<VoiceConnectionException>(() =>
			connection.SetDescriptionAsync("Track 3", TestContext.Current.CancellationToken));

		Assert.Equal(2, DescriptionWarnings().Count);
		// While the server is still there to let go of it.
		await connection.DisconnectAsync(TestContext.Current.CancellationToken);

		List<string> DescriptionWarnings() =>
			[.. log.Warnings.Where(warning => warning.StartsWith("The description could not be set", StringComparison.Ordinal))];
	}

	[Fact]
	public async Task NothingIsSentWhileNotConnected()
	{
		await connection.SendChatAsync(ChatTarget.Channel.Instance, "hello", TestContext.Current.CancellationToken);
		await connection.SetDescriptionAsync("hello", TestContext.Current.CancellationToken);

		Assert.Empty(server.Commands);
	}

	/// <param name="to">The server to connect to; <c>null</c> for the one of the test.</param>
	private async Task Connect(FakeTeamSpeakServer? to = null)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		await connection.ConnectAsync(new ConnectionSettings((to ?? server).Address, "Music", null, Identity, null, null),
			timeout.Token);
	}

	private async Task<ChatMessage> NextMessage() =>
		await messages.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

	private static string EnterView(ushort clientId, string nickname, string uniqueId, ulong channel, string serverGroups,
		int clientType = 0) =>
		TsCommand.BuildToString("notifycliententerview",
			new CommandParameter("reasonid", 0),
			new CommandParameter("ctid", channel),
			new CommandParameter("clid", clientId),
			new CommandParameter("client_nickname", nickname),
			new CommandParameter("client_unique_identifier", uniqueId),
			new CommandParameter("client_type", clientType),
			new CommandParameter("client_servergroups", serverGroups));

	private static async Task<T> Eventually<T>(Func<Task<T?>> find) where T : class
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(TimeSpan.FromSeconds(10));
		while (true)
		{
			if (await find() is { } found)
				return found;
			await Task.Delay(10, patience.Token);
		}
	}

	private static string ServerGroup(ulong id, string name, int type, int sortId) =>
		TsCommand.BuildToString("notifyservergrouplist",
			new CommandParameter("sgid", id),
			new CommandParameter("name", name),
			new CommandParameter("type", type),
			new CommandParameter("iconid", 0),
			new CommandParameter("savedb", 1),
			new CommandParameter("sortid", sortId),
			new CommandParameter("namemode", 0),
			new CommandParameter("n_modifyp", 75),
			new CommandParameter("n_member_addp", 50),
			new CommandParameter("n_member_removep", 50));

	private static string TextMessage(int targetMode, string text, ushort invokerId, string invokerName, string invokerUid) =>
		TsCommand.BuildToString("notifytextmessage",
			new CommandParameter("targetmode", targetMode),
			new CommandParameter("msg", text),
			new CommandParameter("invokerid", invokerId),
			new CommandParameter("invokername", invokerName),
			new CommandParameter("invokeruid", invokerUid));

	public async ValueTask DisposeAsync()
	{
		await connection.DisconnectAsync(TestContext.Current.CancellationToken);
		await server.DisposeAsync();
	}
}
