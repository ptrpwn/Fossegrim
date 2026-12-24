using System.Net;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>Who may control a bot in chat, as the Owner sets it in the app.</summary>
public sealed class ChatRolesTests : BotTest
{
	[Fact]
	public async Task EveryoneControlsTheBotFromItsChannelAtFirst()
	{
		var (_, bot) = await StartWithBot();

		var roles = await bot.Roles();

		Assert.Equal(ChatControlMode.Everyone, roles.Mode);
		Assert.Empty(roles.DjGroups!);
		Assert.Empty(roles.DjUsers!);
		Assert.True(roles.ChannelOnly);
		Assert.True(roles.ListenersMayPlay);
	}

	[Fact]
	public async Task RolesAreSetAndKeptAcrossARestart()
	{
		var (server, bot) = await StartWithBot();

		using var response = await bot.Put("roles", new
		{
			mode = "selected",
			djGroups = new[] { "6", "9" },
			djUsers = new[] { "bob-unique-id=" },
			channelOnly = false,
			listenersMayPlay = false,
		});

		var set = await response.Read<ChatRoles>();
		Assert.Equal(ChatControlMode.Selected, set.Mode);
		Assert.Equal(["6", "9"], set.DjGroups);
		Assert.Equal(["bob-unique-id="], set.DjUsers);
		Assert.False(set.ChannelOnly);
		Assert.False(set.ListenersMayPlay);
		server.Dispose();
		var restarted = bot.On(StartServer());
		var kept = await restarted.Roles();
		Assert.Equal(ChatControlMode.Selected, kept.Mode);
		Assert.Equal(["6", "9"], kept.DjGroups);
		Assert.Equal(["bob-unique-id="], kept.DjUsers);
		Assert.False(kept.ChannelOnly);
		Assert.False(kept.ListenersMayPlay);
	}

	[Fact]
	public async Task GroupsAndUsersAreKeptOnceAndWithoutSpaces()
	{
		var (_, bot) = await StartWithBot();

		using var response = await bot.Put("roles", new
		{
			mode = "selected", djGroups = new[] { " 6", "6 " }, djUsers = new[] { "b=", "a=", "b=" }, channelOnly = true,
			listenersMayPlay = true,
		});

		var set = await response.Read<ChatRoles>();
		Assert.Equal(["6"], set.DjGroups);
		Assert.Equal(["b=", "a="], set.DjUsers);
	}

	[Fact]
	public async Task PagesHearOfChangedRoles()
	{
		var server = StartServer();
		var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);
		await using var events = await EventClient.Connect(server);

		await bot.SetRoles("nobody", djUsers: ["bob-unique-id="]);

		var change = await events.Next<BotSettingsChanged>();
		Assert.Equal(ChatControlMode.Nobody, change.Roles.Mode);
		Assert.Equal(["bob-unique-id="], change.Roles.DjUsers);
		Assert.Equal("Music", change.Settings.Nickname);
		Assert.Equal(change.Version, (await bot.State()).Version);
	}

	[Theory]
	[InlineData("""{"mode":"all","channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"mode":0,"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"mode":"nobody","listenersMayPlay":true}""")]
	[InlineData("""{"mode":"nobody","channelOnly":true}""")]
	[InlineData("""{"mode":"selected","djGroups":[""],"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"mode":"selected","djUsers":["a\u0007"],"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"mode":"selected","djUsers":["a b"],"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"mode":"selected","djGroups":[null],"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("""{"mode":null,"channelOnly":true,"listenersMayPlay":true}""")]
	[InlineData("null")]
	public async Task InvalidRolesAreRefused(string body)
	{
		var (_, bot) = await StartWithBot();

		using var response = await bot.PutJson("roles", body);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal(ChatControlMode.Everyone, (await bot.Roles()).Mode);
	}

	[Fact]
	public async Task TooLongOrTooManyEntriesAreRefused()
	{
		var (_, bot) = await StartWithBot();

		using var tooLong = await bot.Put("roles", new
		{
			mode = "selected", djUsers = new[] { new string('a', 101) }, channelOnly = true, listenersMayPlay = true,
		});
		using var tooMany = await bot.Put("roles", new
		{
			mode = "selected", djGroups = Enumerable.Range(1, 501).Select(i => $"{i}"), channelOnly = true, listenersMayPlay = true,
		});

		Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
		Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
	}

	[Fact]
	public async Task ServerGroupsOfTheTeamSpeakServerCanBeChosenFrom()
	{
		var (server, bot) = await StartWithBot();
		server.Voice.Connection.ServerGroups = [new("6", "DJ"), new("8", "Guest")];
		await ConnectSuccessfully(server, bot);

		var groups = await (await bot.Get("server-groups")).Read<IReadOnlyList<ServerGroup>>();

		Assert.Equal([new ServerGroup("6", "DJ"), new ServerGroup("8", "Guest")], groups);
	}

	[Fact]
	public async Task ServerGroupsAreOnlyKnownWhileConnected()
	{
		var (server, bot) = await StartWithBot();
		server.Voice.Connection.ServerGroups = [new("6", "DJ")];

		using var response = await bot.Get("server-groups");

		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
	}

	[Fact]
	public async Task UsersOnlineOnTheTeamSpeakServerCanBeChosenFrom()
	{
		var (server, bot) = await StartWithBot();
		server.Voice.Connection.OnlineUsers = [new("alice-unique-id=", "Alice"), new("bob-unique-id=", "Bob")];
		await ConnectSuccessfully(server, bot);

		var users = await (await bot.Get("online-users")).Read<IReadOnlyList<OnlineUser>>();

		Assert.Equal([new OnlineUser("alice-unique-id=", "Alice"), new OnlineUser("bob-unique-id=", "Bob")], users);
	}

	[Fact]
	public async Task OnlineUsersAreOnlyKnownWhileConnected()
	{
		var (server, bot) = await StartWithBot();
		server.Voice.Connection.OnlineUsers = [new("alice-unique-id=", "Alice")];

		using var response = await bot.Get("online-users");

		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
	}

	[Fact]
	public async Task RolesOfABotThatDoesNotExistAreNotFound()
	{
		var server = StartServer();
		var bot = new BotClient(server.CreateSignedInClient(), Guid.NewGuid(), server.BotEvents);

		using var response = await bot.Get("roles");

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}
}
