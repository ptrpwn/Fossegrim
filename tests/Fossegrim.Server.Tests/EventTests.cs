using System.Net;
using Fossegrim.Contracts;
using Fossegrim.Server.Events;

namespace Fossegrim.Server.Tests;

/// <summary>What an open web page is told without asking.</summary>
public sealed class EventTests : ServerTest
{
	private static readonly object Settings = new { serverAddress = "ts.example.net", nickname = "Music" };

	// A throwaway test identity that no bot uses, as TS3AudioBot stores it.
	private const string Identity = "MCoDAgbAAgEgAiEA/nlJni5tVdlScGN7aNXC5c5W8wqv4dNYvyJWYa9H1qo=";
	private const ulong KeyOffset = 254;

	[Fact]
	public async Task PageHearsEveryChangeOfAConnection()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		await using var events = await EventClient.Connect(server);

		using var connecting = await bot.Connect();
		Assert.Equal(ConnectionState.Connecting, (await events.Next<BotStateChanged>()).Connection.State);
		(await server.Voice.Connection.NextAttempt()).Succeed();
		Assert.Equal(ConnectionState.Connected, (await events.Next<BotStateChanged>()).Connection.State);
		server.Voice.Connection.Lose("The server stopped.");
		Assert.Equal(
			new BotConnection(ConnectionState.Backoff, "The server stopped."),
			(await events.Next<BotStateChanged>()).Connection);
		using var stopped = await bot.Disconnect();
		var last = await events.Next<BotStateChanged>();

		Assert.Equal(new BotStateChanged(bot.Id, (await bot.State()).Version, "Music",
			new BotConnection(ConnectionState.Stopped, null)), last);
	}

	[Fact]
	public async Task PageBeginsWithAllBotsAsTheyAre()
	{
		var server = StartServer();
		var first = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		var second = await BotClient.Create(server, server.CreateSignedInClient(), Settings);

		await using var events = await EventClient.Connect(server);

		Assert.Equal([first.Id, second.Id], events.Snapshot.Select(bot => bot.Id));
		Assert.Equivalent(await first.State(), events.Snapshot[0], strict: true);
	}

	[Fact]
	public async Task EveryPageIsTold()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		await using var first = await EventClient.Connect(server);
		await using var second = await EventClient.Connect(server);

		using var connecting = await bot.Connect();

		foreach (var page in new[] { first, second })
			Assert.Equal(ConnectionState.Connecting, (await page.Next<BotStateChanged>()).Connection.State);
	}

	[Fact]
	public async Task PageHearsOfChangedSettings()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		await using var events = await EventClient.Connect(server);

		using var changed = await bot.Put("settings",
			new { serverAddress = "ts.example.org", nickname = "Music", channel = "Lobby", serverPassword = "server-pw" });
		var change = await events.Next<BotSettingsChanged>();

		Assert.Equal(
			new BotSettings("ts.example.org", "Music", "Lobby", SecretState.Set, SecretState.NotSet, SecretState.Set),
			change.Settings);
		Assert.Equal(bot.Id, change.BotId);
		Assert.True(change.Version > 1);
		Assert.Equal(change.Version, (await bot.State()).Version);
	}

	[Fact]
	public async Task NoEventContainsASecret()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), new
		{
			serverAddress = "ts.example.net", nickname = "Music", serverPassword = "server-pw", channelPassword = "channel-pw",
		});
		await using var events = await EventClient.Connect(server);

		using var changed = await bot.Put("settings", new
		{
			serverAddress = "ts.example.net", nickname = "Radio", serverPassword = "new-server-pw", channelPassword = "new-channel-pw",
		});
		using var imported = await bot.Put("identity", new { identity = Identity, keyOffset = KeyOffset });
		await events.Next<BotSettingsChanged>();
		await events.Next<BotStateChanged>();
		await events.Next<BotSettingsChanged>();

		foreach (var secret in new[] { "server-pw", "channel-pw", Identity })
			Assert.DoesNotContain(events.Raw, message => message.Contains(secret, StringComparison.Ordinal));
	}

	/// <summary>What the core hands to the event port has no secrets in it, so that no adapter can pass them on.</summary>
	[Fact]
	public async Task NoEventOfTheCoreCarriesASecret()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), new
		{
			serverAddress = "ts.example.net", nickname = "Music", serverPassword = "server-pw", channelPassword = "channel-pw",
		});

		using var changed = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Radio" });
		changed.EnsureSuccessStatusCode();

		Assert.Contains(server.BotEvents.Published, change => change is Core.Bots.BotEvent.SettingsChanged);
		Assert.All(server.BotEvents.Published, change => Assert.False(HoldsASecret(change), $"{change} holds a secret"));
	}

	[Fact]
	public async Task PageEndsWhenItsLoginDoes()
	{
		var server = StartServer();
		using var client = server.CreateSignedInClient();
		await using var events = await EventClient.Connect(client);
		var quiet = Clock.TimerStarts(EventStream.KeepAlive);
		using (await client.Post("/api/v1/logout"))
		{
		}

		// The page may have begun to wait before this test looked for it.
		while (!events.Closed.IsCompleted)
		{
			Clock.Advance(EventStream.KeepAlive);
			await Task.WhenAny(events.Closed, quiet, Task.Delay(50, TestContext.Current.CancellationToken));
		}

		await events.Closed;
	}

	[Fact]
	public async Task QuietPageHearsThatTheServerIsStillThere()
	{
		var server = StartServer();
		await using var events = await EventClient.Connect(server);

		await Eventually.Until(
			() =>
			{
				Clock.Advance(EventStream.KeepAlive);
				return Task.FromResult(events.KeptAlive);
			},
			count => count > 1);
	}

	/// <summary>Nothing reads from the connection, and far more is sent than fits into its buffers.</summary>
	[Fact]
	public async Task PageThatDoesNotReadHoldsUpNobody()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		using var client = server.CreateSignedInClient();
		using var stalled = await client.GetAsync(
			EventClient.Path, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
		await using var reading = await EventClient.Connect(server);

		for (var i = 0; i < 600; i++)
		{
			using var connecting = await bot.Connect();
			using var stopped = await bot.Disconnect();
			var version = (await stopped.Read<BotState>()).Version;
			while ((await reading.Next<BotStateChanged>()).Version < version)
			{
			}
		}

		Assert.Equal(ConnectionState.Stopped, (await bot.State()).Connection.State);
	}

	[Fact]
	public async Task NobodyHearsAnythingWithoutALogin()
	{
		using var client = StartServer().CreatePageClient();

		using var response = await client.GetAsync(
			EventClient.Path, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	private static bool HoldsASecret(object? value) => value switch
	{
		null or string or ValueType => false,
		Core.Bots.Secret => true,
		System.Collections.IEnumerable items => items.Cast<object?>().Any(HoldsASecret),
		_ => value.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
			.Where(property => property.GetIndexParameters().Length == 0)
			.Any(property => HoldsASecret(property.GetValue(value))),
	};
}
