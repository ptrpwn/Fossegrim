using System.Net;
using System.Text;
using Fossegrim.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Fossegrim.Server.Tests;

public sealed class BotSettingsTests : ServerTest
{
	// A throwaway test identity that no bot uses, in both forms it can be imported from.
	private const string TeamSpeakIdentity =
		"254V8iF6ME5jsIqDqS6DdAnGrWg9vwxRUARke2IFRQlAeXMTTXBlcFRjIztHMwEEVGQBMHh4Bl1dYRwiUn0Jc3F1fBtpf0dmB114KT5gETEMFSJlR1hTFFxHLV4Xdn1ACHlJV35yY2xmYlBBaUVBL25sSm5pNXRWZGxTY0dON2FOWEM1YzVXOHdxdjRkTll2eUpXWWE5SDFxbz0=";
	private const string TS3AudioBotKey = "MCoDAgbAAgEgAiEA/nlJni5tVdlScGN7aNXC5c5W8wqv4dNYvyJWYa9H1qo=";
	private const ulong TS3AudioBotOffset = 254;

	private static readonly object Settings = new
	{
		serverAddress = "ts.example.net",
		nickname = "Music",
		channel = "Lobby",
		serverPassword = "secret-server-pw",
	};

	[Fact]
	public async Task SettingsShowOnlyWhetherSecretsAreSet()
	{
		var (_, owner, bot) = await StartWithBot();

		var settings = await owner.Get<BotSettings>($"{bot.Path}/settings");

		Assert.Equal(
			new BotSettings("ts.example.net", "Music", "Lobby", SecretState.Set, SecretState.NotSet, SecretState.Set),
			settings);
	}

	[Fact]
	public async Task ChangedSettingsAreUsedForTheNextConnection()
	{
		var (server, owner, bot) = await StartWithBot();

		using var response = await bot.Put("settings", new
		{
			serverAddress = "other.example.net",
			nickname = "Radio",
			channel = "/5",
			serverPassword = "secret-other-pw",
			channelPassword = "secret-channel-pw",
		});

		var expected = new BotSettings("other.example.net", "Radio", "/5", SecretState.Set, SecretState.Set, SecretState.Set);
		Assert.Equal(expected, await response.Read<BotSettings>());
		Assert.Equal(expected, await owner.Get<BotSettings>($"{bot.Path}/settings"));
		Assert.Equal("Radio", (await bot.State()).Nickname);
		var used = await ConnectionSettings(server, bot);
		Assert.Equal("other.example.net", used.ServerAddress);
		Assert.Equal("Radio", used.Nickname);
		Assert.Equal("/5", used.Channel);
		Assert.Equal("secret-other-pw", used.ServerPassword?.Reveal());
		Assert.Equal("secret-channel-pw", used.ChannelPassword?.Reveal());
	}

	[Fact]
	public async Task ConnectOnStartIsOnUntilAnOwnerTurnsItOffAndStaysWhenItIsLeftOut()
	{
		var (_, owner, bot) = await StartWithBot();
		Assert.True((await owner.Get<BotSettings>($"{bot.Path}/settings")).ConnectOnStart);

		using (var off = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", connectOnStart = false }))
			Assert.False((await off.Read<BotSettings>()).ConnectOnStart);
		using (var leftOut = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Radio" }))
			Assert.False((await leftOut.Read<BotSettings>()).ConnectOnStart);

		Assert.False((await owner.Get<BotSettings>($"{bot.Path}/settings")).ConnectOnStart);
	}

	[Fact]
	public async Task NewBotThatShouldNotConnectOnStartKeepsThat()
	{
		var server = StartServer();
		var owner = server.CreateSignedInClient();

		var bot = await BotClient.Create(server, owner, new { serverAddress = "ts.example.net", nickname = "Music", connectOnStart = false });

		Assert.False((await owner.Get<BotSettings>($"{bot.Path}/settings")).ConnectOnStart);
	}

	[Fact]
	public async Task PasswordThatIsLeftOutStays()
	{
		var (server, _, bot) = await StartWithBot();

		using var response = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music" });

		Assert.Equal(SecretState.Set, (await response.Read<BotSettings>()).ServerPassword);
		var used = await ConnectionSettings(server, bot);
		Assert.Equal("secret-server-pw", used.ServerPassword?.Reveal());
		Assert.Null(used.Channel);
	}

	[Fact]
	public async Task EmptyPasswordIsRemoved()
	{
		var (server, _, bot) = await StartWithBot();

		using var response = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", serverPassword = "" });

		Assert.Equal(SecretState.NotSet, (await response.Read<BotSettings>()).ServerPassword);
		Assert.Null((await ConnectionSettings(server, bot)).ServerPassword);
		Assert.DoesNotContain(SecretFiles(), file => file.Contains("server-password"));
	}

	[Fact]
	public async Task NewServerAddressDropsThePasswords()
	{
		var (server, _, bot) = await StartWithBot();
		using var withChannelPassword = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", channelPassword = "secret-channel-pw" });

		using var response = await bot.Put("settings", new { serverAddress = "other.example.net", nickname = "Music" });

		var settings = await response.Read<BotSettings>();
		Assert.Equal((SecretState.NotSet, SecretState.NotSet), (settings.ServerPassword, settings.ChannelPassword));
		var used = await ConnectionSettings(server, bot);
		Assert.Null(used.ServerPassword);
		Assert.Null(used.ChannelPassword);
		Assert.DoesNotContain(SecretFiles(), file => file.Contains("password"));
	}

	[Fact]
	public async Task SameServerAddressInOtherCaseKeepsThePasswords()
	{
		var (server, _, bot) = await StartWithBot();

		using var response = await bot.Put("settings", new { serverAddress = "TS.Example.net", nickname = "Music" });

		Assert.Equal(SecretState.Set, (await response.Read<BotSettings>()).ServerPassword);
		Assert.Equal("secret-server-pw", (await ConnectionSettings(server, bot)).ServerPassword?.Reveal());
	}

	[Fact]
	public async Task InvalidSettingsChangeNothing()
	{
		var (_, owner, bot) = await StartWithBot();
		var before = await owner.Get<BotSettings>($"{bot.Path}/settings");

		using var response = await bot.Put("settings", new { serverAddress = "other.example.net", nickname = "x", serverPassword = "" });

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal(before, await owner.Get<BotSettings>($"{bot.Path}/settings"));
	}

	[Fact]
	public async Task ChangesAtTheSameTimeAreBothKept()
	{
		var (_, owner, bot) = await StartWithBot();

		var responses = await Task.WhenAll(
			bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", channelPassword = "secret-channel-pw" }),
			bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", serverPassword = "" }),
			bot.Put("identity", new { identity = TeamSpeakIdentity }));

		Assert.All(responses, response => Assert.True(response.IsSuccessStatusCode));
		Assert.Equal(
			new BotSettings("ts.example.net", "Music", null, SecretState.NotSet, SecretState.Set, SecretState.Set),
			await owner.Get<BotSettings>($"{bot.Path}/settings"));
	}

	[Fact]
	public async Task SettingsThatCannotBeStoredAreNotChanged()
	{
		var (_, owner, bot) = await StartWithBot();
		var before = await owner.Get<BotSettings>($"{bot.Path}/settings");
		var secrets = Path.Combine(DataDirectory, "secrets");
		Directory.Move(secrets, secrets + "-moved");

		using var failed = await bot.Put("settings", new { serverAddress = "other.example.net", nickname = "Radio" });

		Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
		Assert.Equal(before, await owner.Get<BotSettings>($"{bot.Path}/settings"));
		Directory.Move(secrets + "-moved", secrets);
		using var changed = await bot.Put("settings", new { serverAddress = "other.example.net", nickname = "Radio" });
		Assert.Equal("Radio", (await changed.Read<BotSettings>()).Nickname);
	}

	[Fact]
	public async Task SettingsCanChangeWhileTheBotIsConnected()
	{
		var (server, _, bot) = await StartWithBot();
		using var connecting = await bot.Connect();
		(await server.Voice.Connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);

		using var response = await bot.Put("settings", new { serverAddress = "other.example.net", nickname = "Radio" });

		var state = await bot.State();
		Assert.Equal(ConnectionState.Connected, state.Connection.State);
		Assert.Equal("Radio", state.Nickname);
	}

	[Fact]
	public async Task SettingsAndSecretsSurviveARestart()
	{
		var first = StartServer();
		using var owner = first.CreateSignedInClient();
		var bot = await BotClient.Create(first, owner, Settings);
		using var changed = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Radio", channelPassword = "secret-channel-pw" });
		using var imported = await bot.Put("identity", new { identity = TeamSpeakIdentity });
		var before = await owner.Get<BotSettings>($"{bot.Path}/settings");
		first.Dispose();

		var second = StartServer();
		using var later = second.CreateSignedInClient();

		Assert.Equal(before, await later.Get<BotSettings>($"{bot.Path}/settings"));
		var used = await ConnectionSettings(second, bot.On(second));
		Assert.Equal("secret-server-pw", used.ServerPassword?.Reveal());
		Assert.Equal("secret-channel-pw", used.ChannelPassword?.Reveal());
		Assert.Equal(TeamSpeakIdentity, used.Identity.Reveal());
	}

	[Fact]
	public async Task EveryBotGetsItsOwnIdentityAndKeepsIt()
	{
		var (server, owner, bot) = await StartWithBot();
		var first = (await ConnectionSettings(server, bot)).Identity.Reveal();
		using var disconnected = await bot.Disconnect();
		var again = (await ConnectionSettings(server, bot)).Identity.Reveal();
		var other = await BotClient.Create(server, owner, Settings);
		using var connecting = await other.Connect();
		var second = (await server.Voice.Connections[1].NextAttempt()).Settings.Identity.Reveal();

		Assert.Matches(@"^\d+V", first);
		Assert.Equal(first, again);
		Assert.NotEqual(first, second);
	}

	[Theory]
	[InlineData(TeamSpeakIdentity, null)]
	[InlineData("\n  " + TeamSpeakIdentity + "\n", null)]
	[InlineData(TS3AudioBotKey, TS3AudioBotOffset)]
	public async Task ImportedIdentityIsUsed(string identity, ulong? keyOffset)
	{
		var (server, _, bot) = await StartWithBot();

		using var response = keyOffset is { } offset
			? await bot.Put("identity", new { identity, keyOffset = offset })
			: await bot.Put("identity", new { identity });

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Empty(await response.Text());
		Assert.Equal(TeamSpeakIdentity, (await ConnectionSettings(server, bot)).Identity.Reveal());
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("not an identity")]
	[InlineData("5Vnot-an-identity")]
	[InlineData("5VAAAA")]
	[InlineData("5VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[InlineData("MCoDAgbAAgEgAiEA")]
	[InlineData("MAoDAgbAAgEgAgEA")] // private key 0
	[InlineData("MEwDAgcAAgEgAiAqdarXd65TBVdtjqLFvzDRCfTAXuUd10Q0SMI4moRzGgIhAIEN+XOwRbdHHZQuPmtGTwofpitOisCJqkJy2NDPlfbP")] // public key only
	public async Task InvalidIdentityIsRefused(string? identity)
	{
		var (server, _, bot) = await StartWithBot();
		using var before = await bot.Put("identity", new { identity = TeamSpeakIdentity });

		using var response = await bot.Put("identity", new { identity });

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal(TeamSpeakIdentity, (await ConnectionSettings(server, bot)).Identity.Reveal());
	}

	[Fact]
	public async Task UnknownBotAnswers404()
	{
		var (_, owner, _) = await StartWithBot();
		var path = $"/api/v1/bots/{Guid.NewGuid()}";

		using var read = await owner.GetAsync($"{path}/settings", TestContext.Current.CancellationToken);
		using var change = await owner.Put($"{path}/settings", Settings);
		using var import = await owner.Put($"{path}/identity", new { identity = TeamSpeakIdentity });

		Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, change.StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, import.StatusCode);
	}

	[Fact]
	public async Task NoEndpointReadsASecretBack()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		using var created = await owner.Post("/api/v1/bots", Settings);
		var bot = await BotClient.Create(server, owner, Settings);
		using var changed = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", serverPassword = "secret-server-pw", channelPassword = "secret-channel-pw" });
		using var imported = await bot.Put("identity", new { identity = TeamSpeakIdentity });
		using var refused = await bot.Put("identity", new { identity = "secret-identity" });
		using var connecting = await bot.Connect();
		(await server.Voice.Connections[1].NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);

		string[] secrets = ["secret-", TeamSpeakIdentity, TS3AudioBotKey];
		foreach (var response in new[] { created, changed, imported, refused, connecting })
			AssertNoSecret(await response.Text());

		var endpoints = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
			.Where(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") ?? false)
			.Select(endpoint => endpoint.RoutePattern.RawText!.Replace("/api/v1/bots/{id:guid}", bot.Path))
			.ToList();
		Assert.Contains($"{bot.Path}/settings", endpoints);
		// The events never end; EventTests look for secrets in them.
		Assert.True(endpoints.Remove(EventClient.Path));
		foreach (var path in endpoints)
		{
			Assert.DoesNotContain("{", path);
			using var response = await owner.GetAsync(path, TestContext.Current.CancellationToken);
			AssertNoSecret(await response.Text());
			AssertNoSecret(response.Headers.ToString());
		}

		void AssertNoSecret(string text) => Assert.All(secrets, secret => Assert.DoesNotContain(secret, text));
	}

	[Fact]
	public async Task SecretsAreOnlyInTheSecretsFolder()
	{
		var (_, _, bot) = await StartWithBot();
		using var changed = await bot.Put("settings", new { serverAddress = "ts.example.net", nickname = "Music", channelPassword = "secret-channel-pw" });
		using var imported = await bot.Put("identity", new { identity = TeamSpeakIdentity });

		var inSecrets = string.Concat(SecretFiles().Select(File.ReadAllText));
		Assert.All(["secret-server-pw", "secret-channel-pw", TeamSpeakIdentity], secret => Assert.Contains(secret, inSecrets));

		var others = Directory.EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories).Except(SecretFiles()).ToList();
		Assert.NotEmpty(others);
		foreach (var file in others)
		{
			var content = await ReadWhileTheServerRuns(file, Encoding.Latin1);
			Assert.All(["secret-", TeamSpeakIdentity, TS3AudioBotKey], secret => Assert.DoesNotContain(secret, content));
		}
	}

	[Fact]
	public async Task OnlyTheServerUserCanReadSecretFiles()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Skip("Unix file modes");
			return;
		}
		await StartWithBot();

		Assert.Equal(2, SecretFiles().Count());
		Assert.All(SecretFiles(), file => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file)));
	}

	private IEnumerable<string> SecretFiles() => Directory.EnumerateFiles(Path.Combine(DataDirectory, "secrets"), "bot-*");

	private async Task<(InMemoryServer Server, HttpClient Owner, BotClient Bot)> StartWithBot()
	{
		var server = StartServer();
		var owner = server.CreateSignedInClient();
		return (server, owner, await BotClient.Create(server, owner, Settings));
	}

	private static async Task<Core.Bots.ConnectionSettings> ConnectionSettings(InMemoryServer server, BotClient bot)
	{
		using var response = await bot.Connect();
		response.EnsureSuccessStatusCode();
		return (await server.Voice.Connection.NextAttempt()).Settings;
	}
}
