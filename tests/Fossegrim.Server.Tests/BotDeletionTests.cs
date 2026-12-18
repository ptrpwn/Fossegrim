using System.Net;
using System.Net.Http.Json;
using Fossegrim.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Fossegrim.Server.Tests;

/// <summary>An Owner deletes a bot: it leaves TeamSpeak, stops, and nothing of it is kept.</summary>
public sealed class BotDeletionTests : PlayerTest
{
	[Fact]
	public async Task DeletedBotIsNoLongerListed()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);
		var kept = await BotClient.Create(server, owner, Settings);

		using var response = await bot.Delete();

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal([kept.Id], (await owner.Get<BotSummary[]>("/api/v1/bots")).Select(listed => listed.Id));
	}

	[Fact]
	public async Task EveryEndpointOfADeletedBotAnswers404()
	{
		var (server, bot) = await StartWithBot();
		using (var deleted = await bot.Delete())
			deleted.EnsureSuccessStatusCode();
		using var client = server.CreateSignedInClient();

		foreach (var (method, path) in new[]
			{
				("DELETE", ""), ("GET", "/state"), ("POST", "/connect"), ("POST", "/disconnect"), ("GET", "/queue"),
				("POST", "/queue"), ("DELETE", $"/queue/{Guid.NewGuid()}"), ("GET", "/history"), ("POST", "/player/play"),
				("POST", "/player/resume"), ("POST", "/player/pause"), ("POST", "/player/stop"), ("PUT", "/player/volume"),
				("POST", "/player/skip"), ("GET", "/settings"), ("PUT", "/settings"), ("GET", "/roles"), ("PUT", "/roles"),
				("GET", "/server-groups"), ("GET", "/online-users"), ("PUT", "/identity"),
			})
		{
			using var request = new HttpRequestMessage(new HttpMethod(method), bot.Path + path);
			if (method is "POST" or "PUT")
				request.Content = JsonContent.Create(Body(path));
			using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
			Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {path} answered {response.StatusCode}");
		}

		static object Body(string path) => path switch
		{
			"/queue" => new { query = Zoo },
			"/player/volume" => new { volume = 10 },
			"/player/skip" => new { currentItemId = Guid.NewGuid() },
			"/settings" => Settings,
			"/roles" => new { mode = "everyone", djGroups = Array.Empty<string>(), djUsers = Array.Empty<string>(), channelOnly = true, listenersMayPlay = true },
			"/identity" => new { identity = "x", keyOffset = 0 },
			_ => new { },
		};
	}

	[Fact]
	public async Task UnknownBotAnswers404()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();

		using var response = await owner.Delete($"/api/v1/bots/{Guid.NewGuid()}");

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	[Fact]
	public async Task ConnectedBotLeavesTeamSpeakBeforeTheAnswer()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		var leave = new TaskCompletionSource();
		connection.HoldDisconnect = leave;

		var deleting = bot.Delete();
		await connection.DisconnectHeld;

		Assert.False(deleting.IsCompleted);
		leave.SetResult();
		using var response = await deleting;
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.False(connection.IsConnected);
	}

	[Fact]
	public async Task BotThatIsConnectingGivesUpItsAttempt()
	{
		var (server, bot) = await StartWithBot();
		using (await bot.Connect())
		{
		}
		var attempt = await server.Voice.Connection.NextAttempt();

		using var response = await bot.Delete();

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		await GivenUp(attempt);
		Assert.False(server.Voice.Connection.IsConnected);
	}

	[Fact]
	public async Task RetryThatIsDueDoesNotBringTheBotBack()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		connection.Lose("The server stopped.");
		await bot.Reaches(ConnectionState.Backoff);
		await connection.Left();

		using var response = await bot.Delete();
		Clock.Advance(TimeSpan.FromMinutes(1));

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.False(connection.HasNextAttempt);
		Assert.False(connection.IsConnected);
	}

	[Fact]
	public async Task FailedBotIsDeleted()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		server.Voice.Connection.Lose("The identity was refused.", Core.Bots.ConnectionFailure.InvalidIdentity);
		await bot.Reaches(ConnectionState.Failed);

		using var response = await bot.Delete();

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		await bot.Gone();
	}

	[Fact]
	public async Task CrashedBotDoesNotComeBack()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		var connection = server.Voice.Connection;
		// The bot starts again after the crash and waits there, before it tries to connect again.
		var hold = new ManualResetEventSlim(false);
		server.BotEvents.Hold = hold;
		connection.Crash();
		await server.BotEvents.Held;

		var deleting = bot.Delete();
		await bot.Gone();
		hold.Set();

		using var response = await deleting;
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		while (connection.HasNextAttempt)
			await GivenUp(await connection.NextAttempt());
		Assert.False(connection.IsConnected);
	}

	[Fact]
	public async Task WhatPlaysIsDisposed()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		var source = await server.Media.NextOpened();

		using var response = await bot.Delete();

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.True(source.IsDisposed);
		Assert.Null(server.Voice.Connection.FakeAudio.Current);
	}

	[Fact]
	public async Task StreamOfATrackThatIsStartingIsGivenUp()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo");
		var held = server.Media.HoldStream(Zoo);
		await ConnectSuccessfully(server, bot);
		using (await bot.Enqueue(Zoo))
			await held.Asked;

		using var response = await bot.Delete();

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		await held.GivenUp;
	}

	[Fact]
	public async Task PagesHearThatTheBotIsGone()
	{
		var (server, bot) = await StartWithBot();
		var other = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		await ConnectSuccessfully(server.Voice.Connections[0], bot);
		await using var member = await EventClient.Connect(server);

		using (var response = await bot.Delete())
			response.EnsureSuccessStatusCode();

		Assert.Equal(new BotConnection(ConnectionState.Stopped, null), (await member.Next<BotStateChanged>()).Connection);
		Assert.Equal(new BotDeleted(bot.Id), await member.Next<BotDeleted>());
		using (await other.Connect())
			Assert.Equal(other.Id, (await member.Next<BotStateChanged>()).BotId);
	}

	[Fact]
	public async Task DeletionIsLogged()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);

		using (var response = await bot.Delete())
			response.EnsureSuccessStatusCode();

		var entry = Assert.Single(server.Logs.Entries, entry => entry.Message.Contains("deleted", StringComparison.Ordinal));
		Assert.Equal(LogLevel.Information, entry.Level);
		Assert.Contains(bot.Id.ToString(), entry.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task NothingOfTheBotIsKept()
	{
		var first = StartServer();
		var owner = first.CreateSignedInClient();
		var bot = await BotClient.Create(first, owner, Settings);
		await bot.SetRoles("nobody", djGroups: ["7"], djUsers: [FakeVoiceConnection.Alice.UniqueId]);
		await Playing(first, bot);
		await Queued(first, bot, Next, "Never Gonna Give You Up");
		Assert.NotEmpty(await bot.History());
		var kept = await BotClient.Create(first, owner, Settings);
		Assert.NotEmpty(SecretFilesOf(bot.Id));

		using (var response = await bot.Delete())
			Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		first.Dispose();
		var later = StartServer();
		using var client = later.CreateSignedInClient();

		Assert.Equal([kept.Id], (await client.Get<BotSummary[]>("/api/v1/bots")).Select(listed => listed.Id));
		Assert.Single(later.Voice.Connections);
		Assert.Empty(SecretFilesOf(bot.Id));
		Assert.NotEmpty(SecretFilesOf(kept.Id));
		using var database = new SqliteConnection($"Data Source={Path.Combine(DataDirectory, "fossegrim.db")};Pooling=False");
		database.Open();
		foreach (var (table, column) in new[]
			{ ("bots", "id"), ("queue_items", "bot_id"), ("played_items", "bot_id"), ("history", "bot_id"), ("dj_groups", "bot_id"), ("dj_users", "bot_id") })
		{
			using var command = database.CreateCommand();
			command.CommandText = $"SELECT count(*) FROM {table} WHERE {column} = $id";
			command.Parameters.AddWithValue("$id", bot.Id.ToString());
			Assert.Equal(0L, (long)command.ExecuteScalar()!);
		}
	}

	private IEnumerable<string> SecretFilesOf(Guid bot) =>
		Directory.EnumerateFiles(Path.Combine(DataDirectory, "secrets"))
			.Where(file => Path.GetFileName(file).Contains(bot.ToString(), StringComparison.Ordinal));

	/// <summary>Completes when the bot has given up the attempt to connect.</summary>
	private static Task GivenUp(FakeConnectAttempt attempt) =>
		Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt.Result.WaitAsync(TimeSpan.FromSeconds(10)));
}
