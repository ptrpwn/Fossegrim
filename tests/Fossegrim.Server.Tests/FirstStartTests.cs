using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Fossegrim.Server.Tests;

public sealed partial class FirstStartTests : ServerTest
{
	[Fact]
	public void CreatesDatabaseAndSecretsFolder()
	{
		StartServer();

		Assert.True(File.Exists(Path.Combine(DataDirectory, "fossegrim.db")));
		Assert.True(Directory.Exists(Path.Combine(DataDirectory, "secrets")));
	}

	[Fact]
	public async Task TellsWhereItIsAndGivesAPassword()
	{
		var server = StartServer();

		Assert.Contains("Open http://192.0.2.7:", server.Output);
		using var response = await InMemoryServer.SignIn(server.CreatePageClient(), PasswordIn(server.Output));
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
	}

	[Fact]
	public async Task PasswordAndLoginsSurviveARestart()
	{
		var first = StartServer();
		var password = PasswordIn(first.Output);
		first.Dispose();

		var second = StartServer();

		Assert.DoesNotContain("Password", second.Output, StringComparison.Ordinal);
		using var response = await InMemoryServer.SignIn(second.CreatePageClient(), password);
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
	}

	[Fact]
	public void EmptyDatabaseIsMigrated()
	{
		Directory.CreateDirectory(DataDirectory);
		File.Create(DatabaseFile).Dispose();

		StartServer();

		Assert.NotEqual(0L, SchemaVersion);
	}

	[Fact]
	public async Task DatabaseOfANewerVersionIsRefused()
	{
		StartServer().Dispose();
		SchemaVersion = 1000;

		var server = await CommandRun.Start(["--data-dir", DataDirectory], Clock);
		var setPassword = await CommandRun.Start(["set-password", "--data-dir", DataDirectory], Clock);

		Assert.Equal(1, server.ExitCode);
		Assert.Equal(1, setPassword.ExitCode);
		Assert.Contains("newer version", server.Error);
		Assert.Equal(1000L, SchemaVersion);
	}

	/// <summary>The original goes on with scripts of its own after the ones both have.</summary>
	[Fact]
	public async Task DatabaseOfALaterOriginalIsRefused()
	{
		StartServer().Dispose();
		Sql("PRAGMA application_id = 0");

		var server = await CommandRun.Start(["--data-dir", DataDirectory], Clock);

		Assert.Equal(1, server.ExitCode);
		Assert.Contains("original Fossegrim", server.Error);
	}

	/// <summary>The last schema of the original that this fork knows, with a bot in it.</summary>
	[Fact]
	public async Task DatabaseOfTheOriginalIsTakenOver()
	{
		Directory.CreateDirectory(DataDirectory);
		Sql(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Recorded/original-0.13.sql"),
			TestContext.Current.CancellationToken));

		var server = StartServer();

		using var client = server.CreateSignedInClient();
		var bot = Assert.Single(await client.Get<Contracts.BotSummary[]>("/api/v1/bots"));
		Assert.Equal("Music", bot.Nickname);
		var state = await client.Get<Contracts.BotState>($"/api/v1/bots/{bot.Id}/state");
		Assert.Equal("Me at the zoo", Assert.Single(state.Queue).Title);
		Assert.Empty(state.Played);
	}

	/// <summary>Before there was an operator. The admin keeps name and password, and stays signed in.</summary>
	[Fact]
	public async Task AccountOfVersion1IsThatOfTheAdmin()
	{
		const string password = "correct horse battery";
		var server = StartServer();
		server.SetPassword(password);
		var passwordHash = (string)Sql("SELECT password_hash FROM accounts")!;
		using var client = server.CreateSignedInClient();
		var loginHash = (string)Sql("SELECT token_hash FROM logins")!;
		await server.DisposeAsync();
		File.Delete(DatabaseFile);
		Sql((await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Recorded/1.0.0.sql"), TestContext.Current.CancellationToken))
			.Replace("{password}", passwordHash, StringComparison.Ordinal)
			.Replace("{login}", loginHash, StringComparison.Ordinal)
			.Replace("{now}", $"{Clock.GetUtcNow().ToUnixTimeMilliseconds()}", StringComparison.Ordinal));
		Assert.Equal(15, SchemaVersion);

		var updated = StartServer();

		using var stillSignedIn = updated.CreatePageClient();
		stillSignedIn.DefaultRequestHeaders.Add("Cookie", client.DefaultRequestHeaders.GetValues("Cookie"));
		Assert.Equal(new Contracts.AccountResponse("Bragi", Contracts.AccountRole.Admin),
			await stillSignedIn.Get<Contracts.AccountResponse>("/api/v1/account"));
		using var signIn = await InMemoryServer.SignIn(updated.CreatePageClient(), password, "Bragi");
		Assert.Equal(System.Net.HttpStatusCode.NoContent, signIn.StatusCode);
		Assert.False((await stillSignedIn.Get<Contracts.OperatorResponse>("/api/v1/operator")).PasswordSet);
	}

	/// <summary>It was on before version 1.4, which writes as little as possible.</summary>
	[Fact]
	public async Task UpdateStopsWritingEachNewTrackIntoTheChannel()
	{
		await StartServer().DisposeAsync();
		Sql("UPDATE server_settings SET now_playing_message = 1");
		SchemaVersion = 16;

		var updated = StartServer();

		using var client = updated.CreateSignedInClient();
		Assert.False((await client.Get<Contracts.ServerSettingsResponse>("/api/v1/server/settings")).NowPlayingMessage.Enabled);
	}

	[Fact]
	public async Task OnlyHashesOfPasswordAndLoginAreStored()
	{
		var server = StartServer();
		var password = PasswordIn(server.Output);
		var login = server.NewLogin();

		foreach (var file in Directory.EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories))
		{
			var content = await ReadWhileTheServerRuns(file, System.Text.Encoding.Latin1);
			Assert.DoesNotContain(password, content);
			Assert.DoesNotContain(login, content);
		}
	}

	[Fact]
	public void OnlyTheServerUserCanReadTheData()
	{
		StartServer();

		AssertPrivate(new DirectoryInfo(DataDirectory));
		AssertPrivate(new DirectoryInfo(SecretsDirectory));
		AssertPrivate(new FileInfo(DatabaseFile));
	}

	[Fact]
	public void LoosePermissionsAreTightenedOnStart()
	{
		const UnixFileMode everyone = (UnixFileMode)0b111_111_111;
		Directory.CreateDirectory(SecretsDirectory);
		File.SetUnixFileMode(SecretsDirectory, everyone);
		File.Create(DatabaseFile).Dispose();
		File.SetUnixFileMode(DatabaseFile, everyone);

		StartServer();

		AssertPrivate(new DirectoryInfo(SecretsDirectory));
		AssertPrivate(new FileInfo(DatabaseFile));
	}

	/// <summary>The password that the server, set-password or install-service printed.</summary>
	internal static string PasswordIn(string output)
	{
		var match = PrintedPassword().Match(output);
		Assert.True(match.Success, $"There is no password in: {output}");
		return match.Groups[1].Value;
	}

	private string DatabaseFile => Path.Combine(DataDirectory, "fossegrim.db");

	private string SecretsDirectory => Path.Combine(DataDirectory, "secrets");

	private long SchemaVersion
	{
		get => (long)Sql("PRAGMA user_version")!;
		set => Sql($"PRAGMA user_version = {value}");
	}

	private object? Sql(string sql)
	{
		using var connection = new SqliteConnection($"Data Source={DatabaseFile};Pooling=False");
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = sql;
		return command.ExecuteScalar();
	}

	private static void AssertPrivate(FileSystemInfo entry)
	{
		const UnixFileMode othersAndGroup = (UnixFileMode)0b000_111_111;
		Assert.Equal((UnixFileMode)0, entry.UnixFileMode & othersAndGroup);
	}

	[GeneratedRegex(@"Password:\s+([a-z2-9]{4}(?:-[a-z2-9]{4}){3})\b")]
	private static partial Regex PrintedPassword();
}
