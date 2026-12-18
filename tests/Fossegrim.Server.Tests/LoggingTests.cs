using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fossegrim.Server.Tests;

public sealed class LoggingTests : ServerTest
{
	private const long FullFile = 10 * 1024 * 1024;

	private string LogsDirectory => Path.Combine(DataDirectory, "logs");

	[Fact]
	public async Task LogsGoToAFileInTheDataDirectory()
	{
		var server = StartServer();
		server.Dispose();

		var log = await File.ReadAllTextAsync(Path.Combine(LogsDirectory, "fossegrim.log"), TestContext.Current.CancellationToken);
		Assert.Matches(@"(?m)^2026-11-25T12:00:00\.000Z info  Fossegrim\.Server: Fossegrim \S+ starts", log);
	}

	[Fact]
	public void OnlyTheServerUserCanReadTheLogs()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Skip("Unix file modes");
			return;
		}
		StartServer().Dispose();

		const UnixFileMode othersAndGroup = (UnixFileMode)0b000_111_111;
		Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(LogsDirectory) & othersAndGroup);
		Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(Path.Combine(LogsDirectory, "fossegrim.log")) & othersAndGroup);
	}

	[Fact]
	public async Task FullFileIsRotatedAndTheOldestOfSevenIsDeleted()
	{
		Directory.CreateDirectory(LogsDirectory);
		await using (var full = File.Create(Path.Combine(LogsDirectory, "fossegrim.log")))
			full.SetLength(FullFile - 10);
		for (var i = 1; i <= 6; i++)
			await File.WriteAllTextAsync(LogFile(i), $"older {i}", TestContext.Current.CancellationToken);

		var server = StartServer();
		server.Dispose();

		Assert.Equal(7, Directory.GetFiles(LogsDirectory).Length);
		Assert.Contains(" starts with its data in ", await File.ReadAllTextAsync(LogFile(0), TestContext.Current.CancellationToken));
		Assert.Equal(FullFile - 10, new FileInfo(LogFile(1)).Length);
		for (var i = 2; i <= 6; i++)
			Assert.Equal($"older {i - 1}", await File.ReadAllTextAsync(LogFile(i), TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task LineBreaksInAMessageCannotStartAnEntryOfTheirOwn()
	{
		var server = StartServer();
		server.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Test").LogWarning("First line\n2026-11-25T12:00:00.000Z crit  Fake: entry\r\nthird\u001b[31m");
		server.Dispose();

		var lines = await File.ReadAllLinesAsync(LogFile(0), TestContext.Current.CancellationToken);
		var first = Array.FindIndex(lines, line => line.EndsWith("Test: First line", StringComparison.Ordinal));
		Assert.Equal("    2026-11-25T12:00:00.000Z crit  Fake: entry", lines[first + 1]);
		Assert.Equal("    third�[31m", lines[first + 2]);
	}

	[Fact]
	public async Task LogLevelIsInformationByDefault()
	{
		using var owner = StartServer().CreateSignedInClient();

		Assert.Equal("""{"level":"information"}""", await Logging(owner));
	}

	[Fact]
	public async Task LogLevelChangesAtOnceAndSurvivesARestart()
	{
		var first = StartServer();
		using var owner = first.CreateSignedInClient();
		await owner.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);
		Assert.DoesNotContain(first.Logs.Entries, entry => entry.Level == LogLevel.Debug);

		using var response = await Put(owner, """{"logging":{"level":"debug"}}""");

		Assert.Equal("""{"level":"debug"}""", await Logging(response));
		await owner.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);
		Assert.Contains(first.Logs.Entries, entry => entry.Level == LogLevel.Debug && entry.Message.Contains("/api/v1/bots"));
		Assert.DoesNotContain(first.Logs.Entries, entry => entry.Level == LogLevel.Trace);

		first.Dispose();
		using var ownerAfterRestart = StartServer().CreateSignedInClient();
		Assert.Equal("""{"level":"debug"}""", await Logging(ownerAfterRestart));
	}

	[Fact]
	public async Task HigherLevelHidesInformation()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		using var _ = await Put(owner, """{"logging":{"level":"warning"}}""");
		var before = server.Logs.Entries.Count;

		(await owner.Put("/api/v1/server/settings", new { playlists = new { limit = 7 } })).EnsureSuccessStatusCode();

		Assert.DoesNotContain(server.Logs.Entries.Skip(before), entry => entry.Level < LogLevel.Warning);
	}

	[Fact]
	public async Task FrameworkLogsOnlyWarningsEvenAtTrace()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		using var _ = await Put(owner, """{"logging":{"level":"trace"}}""");

		await owner.GetAsync("/api/v1/does-not-exist", TestContext.Current.CancellationToken);
		await server.CreateClient().GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);

		Assert.DoesNotContain(server.Logs.Entries, entry =>
			entry.Category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) && entry.Level < LogLevel.Warning);
	}

	[Fact]
	public async Task ChangingAnotherSettingKeepsTheLogLevel()
	{
		using var owner = StartServer().CreateSignedInClient();
		using var first = await Put(owner, """{"logging":{"level":"error"}}""");

		using var response = await Put(owner, """{"playlists":{"limit":7}}""");

		Assert.Equal("""{"level":"error"}""", await Logging(response));
	}

	[Theory]
	[InlineData("""{"logging":{}}""")]
	[InlineData("""{"logging":{"level":null}}""")]
	[InlineData("""{"logging":{"level":"none"}}""")]
	[InlineData("""{"logging":{"level":"verbose"}}""")]
	[InlineData("""{"logging":{"level":"debug, trace"}}""")]
	[InlineData("""{"logging":{"level":1}}""")]
	[InlineData("""{"logging":{"level":99}}""")]
	[InlineData("""{"logging":"debug"}""")]
	public async Task MalformedLogLevelIsRefused(string change)
	{
		using var owner = StartServer().CreateSignedInClient();

		using var response = await Put(owner, change);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
		Assert.Equal("""{"level":"information"}""", await Logging(owner));
	}

	private string LogFile(int number) =>
		Path.Combine(LogsDirectory, number == 0 ? "fossegrim.log" : $"fossegrim.{number}.log");

	private static async Task<string> Logging(HttpClient client)
	{
		using var response = await client.GetAsync("/api/v1/server/settings", TestContext.Current.CancellationToken);
		return await Logging(response);
	}

	private static async Task<string> Logging(HttpResponseMessage response)
	{
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		using var settings = JsonDocument.Parse(await response.Text());
		return settings.RootElement.GetProperty("logging").GetRawText();
	}

	private static Task<HttpResponseMessage> Put(HttpClient client, string body) =>
		client.PutAsync("/api/v1/server/settings",
			new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
}
