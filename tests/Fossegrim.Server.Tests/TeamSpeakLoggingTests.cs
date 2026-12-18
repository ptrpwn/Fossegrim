using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Fossegrim.Contracts;
using Microsoft.Extensions.Logging;
using TSLib.Commands;
using TSLib.Full;
using TSLib.Testing;

namespace Fossegrim.Server.Tests;

/// <summary>TSLib logs to one place for the whole process, so only one server at a time may connect bots through it.</summary>
[CollectionDefinition(nameof(TeamSpeakLoggingTests), DisableParallelization = true)]
public sealed class TeamSpeakLoggingCollection;

[Collection(nameof(TeamSpeakLoggingTests))]
public sealed class TeamSpeakLoggingTests : ServerTest
{
	private const string Password = "web pw Sekret0";
	private const string ServerPassword = "server pw/Sekret1";
	private const string ChangedServerPassword = "changed server pw Sekret2";
	private const string ChannelPassword = "channel pw|Sekret3";
	private const string NotAnIdentity = "not an identity Sekret4";
	private const string Garbage = "garbage Sekret5";

	private static readonly IdentityData ImportedIdentity = IdentityData.GenerateNewIdentity(8);

	[Fact]
	public async Task TeamSpeakLogsAreInTheSameOutput()
	{
		await using var teamSpeak = FakeTeamSpeakServer.Start();
		var server = StartServer(realVoice: true);
		using var owner = server.CreateSignedInClient();
		using var _ = await Put(owner, "/api/v1/server/settings", """{"logging":{"level":"debug"}}""");
		var bot = await BotClient.Create(server, owner, new { serverAddress = teamSpeak.Address, nickname = "Music" });

		await ConnectAndDisconnect(bot);
		server.Dispose();

		Assert.Contains(server.Logs.Entries, entry => entry.Category.StartsWith("TSLib.", StringComparison.Ordinal));
		Assert.Matches(@"(?m)^\S+ dbug  TSLib\.\S+: \[O\] clientinit ", await LogFiles());
	}

	[Fact]
	public async Task NoSecretIsLoggedAtAnyLevel()
	{
		var cancellation = TestContext.Current.CancellationToken;
		await using var teamSpeak = FakeTeamSpeakServer.Start();
		var server = StartServer(realVoice: true);
		server.SetPassword(Password);
		using var ownerClient = server.CreatePageClient();
		(await InMemoryServer.SignIn(ownerClient, Password)).EnsureSuccessStatusCode();
		var login = server.NewLogin();
		using var _ = await Put(ownerClient, "/api/v1/server/settings", """{"logging":{"level":"trace"}}""");

		// Passwords and logins that are almost right, and in places where nobody should send them.
		using (var wrong = await InMemoryServer.SignIn(server.CreatePageClient(), Password + "x"))
			Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
		await Send(server, "/api/v1/bots", ("Cookie", $"fossegrim_login={login}x"));
		await Send(server, "/api/v1/bots", ("Authorization", $"Bearer {login}"));
		await Send(server, $"/api/v1/bots?login={login}&password={Uri.EscapeDataString(Password)}");

		// Bot settings, passwords and identities, also in requests that are refused.
		var bot = await BotClient.Create(server, ownerClient, new
		{
			serverAddress = teamSpeak.Address,
			nickname = "Music",
			channel = "Lobby",
			serverPassword = ServerPassword,
			channelPassword = ChannelPassword,
		});
		var botId = (await bot.State()).Id;
		await using var events = await EventClient.Connect(server);
		var createdIdentity = await File.ReadAllTextAsync(
			Path.Combine(DataDirectory, "secrets", $"bot-{botId}-identity"), cancellation);
		using (var tooLong = await bot.Put("settings", new { serverAddress = teamSpeak.Address, nickname = "Music", serverPassword = new string('x', 300) + Garbage }))
			Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
		using (var malformed = await Put(ownerClient, $"{bot.Path}/settings", $$"""{"serverPassword":"{{Garbage}}", """))
			Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
		using (var invalid = await bot.Put("identity", new { identity = NotAnIdentity }))
			Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
		using (var imported = await bot.Put("identity", new { identity = ImportedIdentity.ToTsIdentity() }))
			Assert.Equal(HttpStatusCode.NoContent, imported.StatusCode);
		using (var changed = await bot.Put("settings", new
		{
			serverAddress = teamSpeak.Address,
			nickname = "Music",
			channel = "Lobby",
			serverPassword = ChangedServerPassword,
		}))
			Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

		await ConnectAndDisconnect(bot);
		await events.Next<BotSettingsChanged>();
		Assert.Contains(
			TsString.Escape(TsCrypt.HashPassword(ChangedServerPassword)), await teamSpeak.Received("clientinit", cancellation));

		// An error that the server does not handle, while it stores secrets.
		Directory.Delete(Path.Combine(DataDirectory, "secrets"), recursive: true);
		using (var failed = await bot.Put("settings", new { serverAddress = teamSpeak.Address, nickname = "Music", serverPassword = Garbage }))
			Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
		server.Dispose();

		Assert.Contains(server.Logs.Entries, entry => entry.Level == LogLevel.Trace && entry.Category.StartsWith("TSLib.", StringComparison.Ordinal));
		Assert.Contains(server.Logs.Entries, entry => entry.Level == LogLevel.Error);
		string[] secrets =
		[
			Password,
			login,
			FirstStartTests.PasswordIn(server.Output),
			ServerPassword,
			TsCrypt.HashPassword(ServerPassword),
			ChangedServerPassword,
			TsCrypt.HashPassword(ChangedServerPassword),
			ChannelPassword,
			TsCrypt.HashPassword(ChannelPassword),
			NotAnIdentity,
			Garbage,
			.. IdentityForms(createdIdentity),
			.. IdentityForms(ImportedIdentity.ToTsIdentity()),
		];
		foreach (var entry in server.Logs.Entries)
		{
			var secret = SecretForms.FindIn(entry.Everything, secrets);
			Assert.True(secret is null, $"'{secret}' is in: {entry.Message}");
		}
		Assert.Null(SecretForms.FindIn(await LogFiles(), secrets));
	}

	/// <summary>The real program in a process of its own, to see everything it writes to the console.</summary>
	[Fact]
	public async Task ConsoleOfTheProgramShowsNoSecret()
	{
		var cancellation = TestContext.Current.CancellationToken;
		await using var teamSpeak = FakeTeamSpeakServer.Start();
		using var program = ProgramRun.Start(["--data-dir", DataDirectory, "--listen", "127.0.0.1:0"]);
		var address = await program.WaitFor(@"Open (?<url>http://\S+) in a browser", cancellation);
		var password = FirstStartTests.PasswordIn((await program.WaitFor(@"Password: .+", cancellation)).Value);
		using var owner = new HttpClient { BaseAddress = new Uri(address.Groups["url"].Value) };
		owner.DefaultRequestHeaders.Add("X-Fossegrim", "1");
		(await InMemoryServer.SignIn(owner, password)).EnsureSuccessStatusCode();
		using var _ = await Put(owner, "/api/v1/server/settings", """{"logging":{"level":"trace"}}""");
		var bot = await BotClient.Create(owner, new
		{
			serverAddress = teamSpeak.Address,
			nickname = "Music",
			serverPassword = ServerPassword,
			channelPassword = ChannelPassword,
		});
		using (var imported = await bot.Put("identity", new { identity = ImportedIdentity.ToTsIdentity() }))
			Assert.Equal(HttpStatusCode.NoContent, imported.StatusCode);
		await ConnectAndDisconnect(bot);
		await program.WaitFor(@"ChangeState Disconnecting -> Disconnected", cancellation);
		var (output, error) = program.Stop();

		// The console shows the password once on purpose.
		Assert.Single(Regex.Matches(output, password));
		Assert.Matches(@"trce: TSLib\.", output);
		string[] secrets =
		[
			ServerPassword,
			TsCrypt.HashPassword(ServerPassword),
			ChannelPassword,
			TsCrypt.HashPassword(ChannelPassword),
			.. IdentityForms(ImportedIdentity.ToTsIdentity()),
		];
		Assert.Null(SecretForms.FindIn(output, secrets));
		Assert.Null(SecretForms.FindIn(error, [.. secrets, password]));
		Assert.Null(SecretForms.FindIn(await LogFiles(), [.. secrets, password]));
	}

	private static async Task ConnectAndDisconnect(BotClient bot)
	{
		using (var connect = await bot.Connect())
			connect.EnsureSuccessStatusCode();
		await bot.Reaches(ConnectionState.Connected);
		using (var disconnect = await bot.Disconnect())
			disconnect.EnsureSuccessStatusCode();
		await bot.Reaches(ConnectionState.Stopped);
	}

	private static IEnumerable<string> IdentityForms(string tsIdentity)
	{
		var identity = IdentityData.FromTsIdentity(tsIdentity).Unwrap();
		return [tsIdentity, identity.PrivateKeyString, identity.PublicKeyString, identity.PublicAndPrivateKeyString];
	}

	private async Task<string> LogFiles()
	{
		var text = new StringBuilder();
		foreach (var file in Directory.GetFiles(Path.Combine(DataDirectory, "logs")))
			text.Append(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
		return text.ToString();
	}

	private static async Task Send(InMemoryServer server, string path, params (string Name, string Value)[] headers)
	{
		using var client = server.CreatePageClient();
		using var request = new HttpRequestMessage(HttpMethod.Get, path);
		foreach (var (name, value) in headers)
			request.Headers.TryAddWithoutValidation(name, value);
		using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	private static Task<HttpResponseMessage> Put(HttpClient client, string path, string body) =>
		client.PutAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
}
