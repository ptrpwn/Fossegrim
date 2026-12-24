using System.Net;
using System.Text;
using System.Text.Json;
using Fossegrim.Contracts;
using Fossegrim.Media.Processes;
using Fossegrim.Media.Tests;

namespace Fossegrim.Server.Tests;

/// <summary>The server finds its tools, keeps its own yt-dlp, and tells what is missing or too old.</summary>
public sealed class ToolTests : BotTest
{
	private const string Version = FakeGitHub.RecordedVersion;
	private const string Deno = "deno 2.9.8 (stable, release, x86_64-unknown-linux-gnu)\nv8 14.5.201.2-rusty\ntypescript 5.9.2\n";
	private const string Ffmpeg = "ffmpeg version 9.1 Copyright (c) 2000-2026 the FFmpeg developers\n";
	private const string Zoo = "https://www.youtube.com/watch?v=jNQXAC9IVRw";

	private static readonly byte[] Program = Encoding.UTF8.GetBytes($"#!/bin/sh\necho {Version}\n");

	private string ToolFolder => Path.Combine(DataDirectory, "tools");

	/// <summary>The server's own copy of the version that GitHub has.</summary>
	private string ManagedFile => ManagedFileOf(Version);

	/// <summary>A path that is absolute on this machine, as the server requires of one the Owner sets.</summary>
	private static string AbsolutePath(params string[] parts) => Path.Combine([Path.GetPathRoot(Path.GetTempPath())!, .. parts]);

	[Fact]
	public async Task ServerStartsWithoutAnyToolAndListsWhatIsMissing()
	{
		var server = StartServer();

		var status = await server.CheckedStatus();

		var missing = new ToolStatus(ToolState.Missing, null);
		Assert.Equal(new ToolsStatus(missing, missing, missing), status.Tools);
	}

	/// <summary>
	/// After a restart the bots are often back before the server has found yt-dlp. They would skip their whole playlist.
	/// </summary>
	[Fact]
	public async Task TracksWaitUntilTheToolsAreFound()
	{
		using var checking = new ManualResetEventSlim();
		var server = StartServer(realMedia: true, prepare: server =>
		{
			Directory.CreateDirectory(Path.GetDirectoryName(ManagedFile)!);
			File.WriteAllBytes(ManagedFile, Program);
			server.Tools.Install("ffmpeg", _ =>
			{
				checking.Wait(TimeSpan.FromSeconds(30));
				return new ProcessResult(0, Ffmpeg, "");
			});
			server.Tools.InstallAt(ToolFolder, request => request.Arguments.Contains("--version")
				? AnswersWithItsVersion(request)
				: new ProcessResult(0, $$"""{"title":"Me at the zoo","duration":19,"webpage_url":"{{Zoo}}","url":"https://example.org/audio"}""", ""));
		});
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);

		using var added = await bot.Enqueue(Zoo);
		Assert.Equal(HttpStatusCode.Accepted, added.StatusCode);
		await Task.Delay(300, TestContext.Current.CancellationToken);
		Assert.Equal(QueueItemState.Resolving, Assert.Single((await bot.State()).Queue).State);
		checking.Set();

		await bot.Has(state => state.Queue is [{ State: QueueItemState.Ready, Title: "Me at the zoo" }], "found");
		Assert.DoesNotContain(server.Tools.Runs, run => run.FileName == "yt-dlp");
	}

	[Fact]
	public async Task StatusShowsTheToolsWithoutTheirPaths()
	{
		var server = StartServer();
		using var client = server.CreateSignedInClient();
		await server.CheckedStatus();

		using var response = await client.GetAsync("/api/v1/server/status", TestContext.Current.CancellationToken);
		using var status = JsonDocument.Parse(await response.Text());

		Assert.Equal(
			"""{"ytDlp":{"state":"missing","version":null},"ffmpeg":{"state":"missing","version":null},"deno":{"state":"missing","version":null}}""",
			status.RootElement.GetProperty("tools").GetRawText());
	}

	[Fact]
	public async Task OfficialYtDlpIsDownloadedIntoTheDataDirectory()
	{
		var server = StartServer(prepare: server =>
		{
			server.Tools.GitHub.Release(Version, Program);
			server.Tools.InstallAt(ToolFolder, AnswersWithItsVersion);
			server.Tools.Install("ffmpeg", Ffmpeg);
			server.Tools.Install("deno", Deno);
		});

		var status = await server.CheckedStatus();

		Assert.Equal(
			new ToolsStatus(new ToolStatus(ToolState.Found, Version), new ToolStatus(ToolState.Found, "9.1"), new ToolStatus(ToolState.Found, "2.9.8")),
			status.Tools);
		Assert.Equal(Program, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task CopyThatDoesNotMatchItsChecksumIsRejected()
	{
		var server = StartServer(prepare: server =>
		{
			server.Tools.GitHub.Release(Version, Program, FakeGitHub.RecordedChecksums);
			server.Tools.InstallAt(ToolFolder, AnswersWithItsVersion);
		});

		var status = await server.CheckedStatus();

		Assert.Equal(new ToolStatus(ToolState.Missing, null), status.Tools.YtDlp);
		Assert.False(File.Exists(ManagedFile));
		Assert.Contains(server.Logs.Entries, entry => entry.Message.Contains("SHA-256 checksum", StringComparison.Ordinal));
	}

	[Fact]
	public async Task UpdatesAreCheckedAgainADayLater()
	{
		var server = StartServer(prepare: server => server.Tools.InstallAt(ToolFolder, AnswersWithItsVersion));
		await server.CheckedStatus();
		server.Tools.GitHub.Release(Version, Program);

		Clock.Advance(TimeSpan.FromDays(1));

		await Until(server, status => status.Tools.YtDlp == new ToolStatus(ToolState.Found, Version));
	}

	[Fact]
	public async Task YtDlpUsesManagedCopyWithUpdatesByDefault()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();

		Assert.Equal(
			"""{"source":"managed","path":null,"updates":true,"denoPath":null}""",
			await YtDlpSettings(owner));
	}

	[Fact]
	public async Task OwnerSwitchesToTheSystemYtDlpWithoutUpdates()
	{
		var path = AbsolutePath("opt", "yt-dlp", "yt-dlp");
		var server = StartServer(prepare: server => server.Tools.InstallAt(path, _ => new ProcessResult(0, "2026.10.26\n", "")));
		using var owner = server.CreateSignedInClient();
		await server.CheckedStatus();
		var asked = server.Tools.GitHub.Requests.Count;

		var system = $$"""{"source":"system","path":{{JsonSerializer.Serialize(path)}},"updates":false,"denoPath":null}""";
		using var response = await Put(owner, $$"""{"ytDlp":{{system}}}""");

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal(system, await YtDlpSettings(owner));
		await Until(server, status => status.Tools.YtDlp == new ToolStatus(ToolState.Found, "2026.10.26"));
		Assert.Equal(asked, server.Tools.GitHub.Requests.Count);
	}

	[Fact]
	public async Task SystemYtDlpIsKeptAfterARestart()
	{
		var first = StartServer();
		using (var owner = first.CreateSignedInClient())
		using (await Put(owner, """{"ytDlp":{"source":"system","updates":false}}""")) { }
		first.Dispose();

		var server = StartServer(prepare: server =>
		{
			server.Tools.Install("yt-dlp", "2026.10.26\n");
			server.Tools.GitHub.Release(Version, Program);
		});

		Assert.Equal(new ToolStatus(ToolState.Found, "2026.10.26"), (await server.CheckedStatus()).Tools.YtDlp);
		Assert.Empty(server.Tools.GitHub.Requests);
	}

	[Fact]
	public async Task OwnerSetsWhereDenoIs()
	{
		var path = AbsolutePath("opt", "deno", "deno");
		var server = StartServer(prepare: server => server.Tools.InstallAt(path, _ => new ProcessResult(0, Deno, "")));
		using var owner = server.CreateSignedInClient();
		await server.CheckedStatus();

		using var _ = await Put(owner, $$$"""{"ytDlp":{"source":"managed","updates":true,"denoPath":{{{JsonSerializer.Serialize(path)}}}}}""");

		await Until(server, status => status.Tools.Deno == new ToolStatus(ToolState.Found, "2.9.8"));
	}

	[Theory]
	[InlineData("""{"ytDlp":{"source":"system","path":"yt-dlp","updates":false}}""")]
	[InlineData("""{"ytDlp":{"source":"system","path":"bin/yt-dlp","updates":false}}""")]
	[InlineData("""{"ytDlp":{"source":"managed","updates":true,"denoPath":"deno"}}""")]
	[InlineData("""{"ytDlp":{"source":"managed","updates":true,"denoPath":"/opt/\u0000deno"}}""")]
	[InlineData("""{"ytDlp":{"source":"pip","updates":true}}""")]
	[InlineData("""{"ytDlp":{"source":1,"updates":true}}""")]
	[InlineData("""{"ytDlp":{"source":"system"}}""")]
	[InlineData("""{"ytDlp":{"updates":false}}""")]
	public async Task SettingsThatCannotWorkAreRefused(string change)
	{
		using var owner = StartServer().CreateSignedInClient();

		using var response = await Put(owner, change);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
		Assert.Equal("""{"source":"managed","path":null,"updates":true,"denoPath":null}""", await YtDlpSettings(owner));
	}

	[Fact]
	public async Task PathThatIsTooLongIsRefused()
	{
		using var owner = StartServer().CreateSignedInClient();

		using var response = await Put(owner, JsonSerializer.Serialize(new
		{
			ytDlp = new { source = "system", path = "/" + new string('a', 1024), updates = false },
		}));

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
	}

	[Fact]
	public async Task YtDlpThatIsTooOldGivesANotificationAndAStatusAndIsUpdated()
	{
		var tooOld = Recorded("too-old.stderr.txt");
		var old = ManagedFileOf("2026.10.26");
		Directory.CreateDirectory(Path.GetDirectoryName(old)!);
		await File.WriteAllTextAsync(old, "#!/bin/sh\necho 2026.10.26\n", TestContext.Current.CancellationToken);
		var server = StartServer(realMedia: true, prepare: server =>
		{
			server.Tools.GitHub.Release("2026.10.26", Program);
			server.Tools.InstallAt(ToolFolder, request => request.Arguments.Contains("--version")
				? AnswersWithItsVersion(request)
				: new ProcessResult(1, "", tooOld));
		});
		var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);
		await Until(server, status => status.Tools.YtDlp == new ToolStatus(ToolState.Found, "2026.10.26"));
		server.Tools.GitHub.Release(Version, Program);
		await using var events = await EventClient.Connect(server);

		using var _ = await bot.Enqueue(Zoo);

		var notification = await events.NextOf<Notification>();
		Assert.Equal(new Notification(NotificationKind.YtDlpTooOld, "yt-dlp is too old for YouTube. The server looks for a newer one.", null), notification);
		await Until(server, status => status.Tools.YtDlp == new ToolStatus(ToolState.Found, Version));
		Assert.Equal(Program, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task SystemYtDlpThatIsTooOldStaysSo()
	{
		var tooOld = Recorded("too-old.stderr.txt");
		var server = StartServer(realMedia: true, prepare: server => server.Tools.Install("yt-dlp", request =>
			request.Arguments.Contains("--version") ? new ProcessResult(0, "2026.10.26\n", "") : new ProcessResult(1, "", tooOld)));
		var owner = server.CreateSignedInClient();
		using (await Put(owner, """{"ytDlp":{"source":"system","updates":false}}""")) { }
		await Until(server, status => status.Tools.YtDlp.State == ToolState.Found);
		var bot = await BotClient.Create(server, owner, Settings);
		await using var events = await EventClient.Connect(server);

		using var _ = await bot.Enqueue(Zoo);

		var notification = await events.NextOf<Notification>();
		Assert.Equal(NotificationKind.YtDlpTooOld, notification.Kind);
		Assert.Equal("yt-dlp is too old for YouTube. Update it, or let the server keep its own copy.", notification.Text);
		Assert.Equal(new ToolStatus(ToolState.TooOld, "2026.10.26"), (await server.Status()).Tools.YtDlp);
	}

	[Fact]
	public async Task OwnerHasTheToolsCheckedAgainAfterInstallingOne()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		await server.CheckedStatus();
		server.Tools.Install("ffmpeg", Ffmpeg);

		using var response = await owner.PostAsync("/api/v1/server/tool-checks", null, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var tools = JsonSerializer.Deserialize<ToolsStatus>(await response.Text(), JsonSerializerOptions.Web);
		Assert.Equal(new ToolStatus(ToolState.Found, "9.1"), tools!.Ffmpeg);
		Assert.Equal(new ToolStatus(ToolState.Found, "9.1"), (await server.Status()).Tools.Ffmpeg);
	}

	private string ManagedFileOf(string version) => Path.Combine(ToolFolder, $"yt-dlp-{version}", FakeGitHub.Program);

	/// <summary>The fake copy prints the version that its file names, as the real program would.</summary>
	private static ProcessResult AnswersWithItsVersion(ProcessRequest request) => File.Exists(request.FileName)
		? new ProcessResult(0, File.ReadAllText(request.FileName).Split("echo ")[1], "")
		: throw new Core.Media.MediaException(Core.Media.MediaProblem.ToolFailed, "yt-dlp could not be started");

	private static string Recorded(string name) =>
		File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", name));

	private static Task Until(InMemoryServer server, Func<ServerStatus, bool> condition) =>
		Eventually.Until(server.Status, condition);

	private static async Task<string> YtDlpSettings(HttpClient client)
	{
		using var response = await client.GetAsync("/api/v1/server/settings", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		using var settings = JsonDocument.Parse(await response.Text());
		return settings.RootElement.GetProperty("ytDlp").GetRawText();
	}

	private static Task<HttpResponseMessage> Put(HttpClient client, string body) =>
		client.PutAsync("/api/v1/server/settings",
			new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
}
