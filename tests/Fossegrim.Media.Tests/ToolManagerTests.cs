using System.Runtime.InteropServices;
using System.Text;
using Fossegrim.Core.Settings;
using Fossegrim.Media.Processes;
using Fossegrim.Media.Tools;
using Microsoft.Extensions.Time.Testing;

namespace Fossegrim.Media.Tests;

/// <summary>
/// The tool checks and the server's own yt-dlp, on the process seam with GitHub's recorded release. The tool directory is
/// a fresh directory of the test.
/// </summary>
public sealed class ToolManagerTests : IAsyncDisposable
{
	private const string Version = FakeGitHub.RecordedVersion;

	private static readonly byte[] Program = ProgramOf(Version);

	private readonly string directory = Directory.CreateTempSubdirectory("fossegrim-tools-").FullName;
	private readonly FakeProcessRunner runner = new();
	private readonly FakeGitHub gitHub = new();
	private readonly FakeSearchPath searchPath = new();
	private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
	private readonly MediaTools tools = new();
	private readonly RecordingLogger<ToolManager> log = new();
	private readonly ToolManager manager;

	public ToolManagerTests()
	{
		// The copy answers with its version once it is in place, as the real program would.
		runner.Install(ManagedFile, request => File.Exists(request.FileName)
			? new ProcessResult(0, Encoding.UTF8.GetString(File.ReadAllBytes(request.FileName)).Split("echo ")[1], "")
			: throw new Core.Media.MediaException(Core.Media.MediaProblem.ToolFailed, "yt-dlp could not be started"));
		manager = new ToolManager(runner, new GitHubReleases(gitHub, clock), searchPath,
			new ManagedYtDlp(directory, "yt-dlp_linux"), tools, clock, log);
	}

	private string ManagedFile => Path.Combine(directory, "yt-dlp");

	[Fact]
	public void NothingIsKnownBeforeTheFirstCheck()
	{
		var checking = new ToolStatus(ToolState.Checking, null);

		Assert.Equal(new ToolsStatus(checking, checking, checking), manager.Status);
	}

	[Fact]
	public async Task YtDlpIsRunOnlyOnceItIsFound()
	{
		gitHub.Release(Version, Program);
		var searching = new YoutubeSource(runner, tools).ResolveAsync("me at the zoo", 1, TestContext.Current.CancellationToken);
		Assert.Empty(runner.Runs);

		await Check();

		// This one answers with its version whatever it is asked.
		await Assert.ThrowsAsync<Core.Media.MediaException>(() => searching);
		Assert.Equal(ManagedFile, runner.Runs[^1].Request.FileName);
		Assert.Contains("ytsearch1:me at the zoo", runner.Runs[^1].Request.Arguments);
	}

	/// <summary>It then fails with a reason, instead of waiting for ever.</summary>
	[Fact]
	public async Task NothingWaitsAnyLongerOnceTheCheckFoundNothing()
	{
		var searching = new YoutubeSource(runner, tools).ResolveAsync("me at the zoo", 1, TestContext.Current.CancellationToken);

		await Check();

		var failure = await Assert.ThrowsAsync<Core.Media.MediaException>(() => searching);
		Assert.Contains("could not be started", failure.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task OfficialReleaseIsDownloadedIntoTheToolDirectory()
	{
		gitHub.Release(Version, Program);

		await Check();

		Assert.Equal(Program, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
		if (!OperatingSystem.IsWindows())
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(ManagedFile));
		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
		Assert.Equal(ManagedFile, tools.YtDlp);
		Assert.Equal(
			[FakeGitHub.LatestRelease,
				$"https://github.com/yt-dlp/yt-dlp/releases/download/{Version}/SHA2-256SUMS",
				$"https://github.com/yt-dlp/yt-dlp/releases/download/{Version}/yt-dlp_linux"],
			gitHub.RequestedAddresses);
		Assert.Equal([ManagedFile], Directory.GetFiles(directory));
		// There was none before it.
		Assert.Contains($"yt-dlp {Version} was downloaded", log.Messages);
	}

	[Fact]
	public async Task DownloadWithAnotherChecksumIsRejected()
	{
		// The recorded checksum belongs to the real program, not to the few bytes served here.
		gitHub.Release(Version, Program, FakeGitHub.RecordedChecksums);

		await Check();

		Assert.Empty(Directory.GetFiles(directory));
		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.YtDlp);
	}

	[Fact]
	public async Task ReleaseWithoutAChecksumForTheProgramIsRejected()
	{
		gitHub.Release(Version, Program, FakeGitHub.RecordedChecksums.Replace("  yt-dlp_linux\n", "  yt-dlp_linux_old\n"));

		await Check();

		Assert.Empty(Directory.GetFiles(directory));
		Assert.DoesNotContain($"https://github.com/yt-dlp/yt-dlp/releases/download/{Version}/yt-dlp_linux", gitHub.RequestedAddresses);
	}

	[Theory]
	[InlineData("https://example.com/yt-dlp/yt-dlp/releases/tag/2026.11.23")]
	[InlineData("https://github.com/yt-dlp/yt-dlp/releases")]
	[InlineData("https://github.com/yt-dlp/yt-dlp/releases/tag/2026.11.23/../../../../../else")]
	[InlineData("https://github.com/yt-dlp/yt-dlp/releases/tag/nightly")]
	public async Task NothingIsDownloadedWithoutAReleaseOfYtDlp(string latest)
	{
		gitHub.Release(Version, Program);
		gitHub.Redirect(FakeGitHub.LatestRelease, latest);

		await Check();

		Assert.Equal([FakeGitHub.LatestRelease], gitHub.RequestedAddresses);
		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.YtDlp);
	}

	/// <summary>Such as when the server starts before the network does.</summary>
	[Fact]
	public async Task DownloadThatFailedIsTriedAgainSoon()
	{
		manager.Start();
		await Until(() => manager.Status.YtDlp.State == ToolState.Missing);

		gitHub.Release(Version, Program);
		clock.Advance(ToolManager.RetryInterval);

		await Until(() => manager.Status.YtDlp.Version == Version);
	}

	[Fact]
	public async Task CurrentCopyIsKept()
	{
		await WriteManagedCopy(Version);
		gitHub.Release(Version, Program);

		await Check();

		Assert.Equal([FakeGitHub.LatestRelease], gitHub.RequestedAddresses);
		Assert.Equal(ProgramOf(Version), await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
	}

	[Fact]
	public async Task OlderCopyIsReplaced()
	{
		await WriteManagedCopy("2026.10.26");
		gitHub.Release(Version, Program);

		await Check();

		Assert.Equal(Program, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
		Assert.Contains($"yt-dlp {Version} was downloaded, in place of 2026.10.26", log.Messages);
	}

	[Fact]
	public async Task CopyStaysWhenGitHubCannotBeReached()
	{
		await WriteManagedCopy("2026.10.26");

		await Check();

		Assert.Equal(ProgramOf("2026.10.26"), await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
		Assert.Equal(new ToolStatus(ToolState.Found, "2026.10.26"), manager.Status.YtDlp);
		Assert.Equal(ManagedFile, tools.YtDlp);
	}

	[Fact]
	public async Task WithoutUpdatesGitHubIsNeverAsked()
	{
		gitHub.Release(Version, Program);
		manager.ApplySettings(ToolSettings.Default with { YtDlpUpdates = false });

		await Check();

		Assert.Empty(gitHub.Requests);
		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.YtDlp);
	}

	[Fact]
	public async Task UpdatesAreCheckedOnStartAndOnceADay()
	{
		gitHub.Release(Version, Program);
		manager.Start();
		await Until(() => manager.Status.YtDlp.Version == Version);

		var next = ProgramOf("2026.12.01");
		gitHub.Release("2026.12.01", next);
		clock.Advance(TimeSpan.FromHours(23));
		clock.Advance(TimeSpan.FromHours(1));
		await Until(() => manager.Status.YtDlp.Version == "2026.12.01");

		Assert.Equal(next, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
		Assert.Equal(2, gitHub.RequestedAddresses.Count(address => address == FakeGitHub.LatestRelease));
	}

	[Fact]
	public async Task SystemYtDlpIsTakenFromTheSearchPathWithoutAskingGitHub()
	{
		gitHub.Release(Version, Program);
		runner.Install(searchPath.Add("yt-dlp"), "2026.10.26\n");
		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System });

		await Check();

		Assert.Empty(gitHub.Requests);
		Assert.Equal(new ToolStatus(ToolState.Found, "2026.10.26"), manager.Status.YtDlp);
		Assert.Equal("/usr/bin/yt-dlp", tools.YtDlp);
		var probe = runner.Runs.Single(run => run.Request.FileName == "/usr/bin/yt-dlp").Request;
		Assert.Equal(["--ignore-config", "--version"], probe.Arguments);
	}

	[Fact]
	public async Task SystemYtDlpCanHaveItsOwnPath()
	{
		runner.Install("/opt/yt-dlp/yt-dlp", "2026.11.23\n");
		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System, YtDlpPath = "/opt/yt-dlp/yt-dlp" });

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Found, "2026.11.23"), manager.Status.YtDlp);
		Assert.Equal("/opt/yt-dlp/yt-dlp", tools.YtDlp);
	}

	[Fact]
	public async Task MissingSystemYtDlpIsReported()
	{
		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System });

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.YtDlp);
	}

	[Fact]
	public async Task FfmpegIsTakenFromTheSearchPath()
	{
		runner.Install(searchPath.Add("ffmpeg"), "ffmpeg version 9.1 Copyright (c) 2000-2026 the FFmpeg developers\nbuilt with gcc 16.1\n");

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Found, "9.1"), manager.Status.Ffmpeg);
		Assert.Equal("/usr/bin/ffmpeg", tools.Ffmpeg);
		Assert.Equal(["-version"], runner.Runs.Single(run => run.Request.FileName == "/usr/bin/ffmpeg").Request.Arguments);
	}

	[Fact]
	public async Task FfmpegThatDoesNotRunIsMissing()
	{
		searchPath.Add("ffmpeg");

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.Ffmpeg);
	}

	[Theory]
	[InlineData("deno 2.9.8 (stable, release, x86_64-unknown-linux-gnu)\nv8 14.5.201.2-rusty\ntypescript 5.9.2\n", "2.9.8")]
	[InlineData("deno 2.3.0 (stable, release, aarch64-apple-darwin)\n", "2.3.0")]
	[InlineData("deno 10.0.0 (stable, release, x86_64-pc-windows-msvc)\n", "10.0.0")]
	public async Task DenoFromVersion230OnIsYtDlpsJavaScriptRuntime(string output, string version)
	{
		runner.Install(searchPath.Add("deno"), output);

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Found, version), manager.Status.Deno);
		Assert.Equal("/usr/bin/deno", tools.Deno);
		Assert.Equal(["--version"], runner.Runs.Single(run => run.Request.FileName == "/usr/bin/deno").Request.Arguments);
	}

	[Theory]
	[InlineData("deno 2.2.12 (stable, release, x86_64-unknown-linux-gnu)\n", "2.2.12")]
	[InlineData("deno 1.46.3 (stable, release, x86_64-unknown-linux-gnu)\n", "1.46.3")]
	public async Task OlderDenoIsTooOld(string output, string version)
	{
		runner.Install(searchPath.Add("deno"), output);

		await Check();

		Assert.Equal(new ToolStatus(ToolState.TooOld, version), manager.Status.Deno);
		Assert.Null(tools.Deno);
	}

	[Theory]
	[InlineData("deno (stable, release, x86_64-unknown-linux-gnu)\n")]
	[InlineData("Deno version 3\n")]
	public async Task DenoWithAVersionThatCannotBeReadIsNotUsedAndTheOtherToolsAreStillChecked(string output)
	{
		runner.Install(searchPath.Add("deno"), output);
		runner.Install(searchPath.Add("ffmpeg"), "ffmpeg version 8.0 Copyright (c) 2000-2025 the FFmpeg developers\n");
		runner.Install(searchPath.Add("yt-dlp"), "2026.10.26\n");
		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System });

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.Deno);
		Assert.Null(tools.Deno);
		Assert.Equal(new ToolStatus(ToolState.Found, "8.0"), manager.Status.Ffmpeg);
		Assert.Equal(new ToolStatus(ToolState.Found, "2026.10.26"), manager.Status.YtDlp);
	}

	[Fact]
	public async Task DenoCanHaveItsOwnPath()
	{
		runner.Install("/opt/deno/deno", "deno 2.9.8 (stable, release, x86_64-unknown-linux-gnu)\n");
		manager.ApplySettings(ToolSettings.Default with { DenoPath = "/opt/deno/deno" });

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Found, "2.9.8"), manager.Status.Deno);
		Assert.Equal("/opt/deno/deno", tools.Deno);
	}

	[Fact]
	public async Task MissingDenoGivesYtDlpNoRuntime()
	{
		await Check();

		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.Deno);
		Assert.Null(tools.Deno);
	}

	[Fact]
	public async Task ChangedSettingsAreCheckedAtOnce()
	{
		runner.Install(searchPath.Add("yt-dlp"), "2026.10.26\n");
		manager.ApplySettings(ToolSettings.Default with { YtDlpUpdates = false });
		manager.Start();
		await Until(() => manager.Status.YtDlp.State == ToolState.Missing);

		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System, YtDlpUpdates = false });

		await Until(() => manager.Status.YtDlp.State == ToolState.Found);
		Assert.Equal("/usr/bin/yt-dlp", tools.YtDlp);
	}

	[Fact]
	public async Task YtDlpThatIsTooOldIsReportedOnceAndAnUpdateIsTriedAtOnce()
	{
		await WriteManagedCopy("2026.10.26");
		gitHub.Release("2026.10.26", ProgramOf("2026.10.26"));
		manager.Start();
		await Until(() => manager.Status.YtDlp.State == ToolState.Found);
		var reports = new List<bool>();
		manager.YtDlpTooOld += reports.Add;
		gitHub.Release(Version, Program);
		var answering = gitHub.Hold();

		tools.ReportYtDlpTooOld();
		tools.ReportYtDlpTooOld();

		Assert.Equal([true], reports);
		Assert.Equal(new ToolStatus(ToolState.TooOld, "2026.10.26"), manager.Status.YtDlp);
		await Until(() => gitHub.RequestedAddresses.Count(address => address == FakeGitHub.LatestRelease) == 2);
		answering.SetResult();
		await Until(() => manager.Status.YtDlp == new ToolStatus(ToolState.Found, Version));
	}

	[Fact]
	public async Task YtDlpStaysTooOldUntilAnotherVersionIsThere()
	{
		await WriteManagedCopy(Version);
		gitHub.Release(Version, Program);
		await Check();

		tools.ReportYtDlpTooOld();
		await Check();

		Assert.Equal(new ToolStatus(ToolState.TooOld, Version), manager.Status.YtDlp);
	}

	[Fact]
	public async Task YtDlpIsNoLongerTooOldOnceItWorksAgain()
	{
		runner.Install(searchPath.Add("yt-dlp"), "2025.09.26\n");
		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System });
		await Check();
		var reports = new List<bool>();
		manager.YtDlpTooOld += reports.Add;
		tools.ReportYtDlpTooOld();

		tools.ReportYtDlpWorked();

		Assert.Equal(new ToolStatus(ToolState.Found, "2025.09.26"), manager.Status.YtDlp);
		await Check();
		Assert.Equal(new ToolStatus(ToolState.Found, "2025.09.26"), manager.Status.YtDlp);
		tools.ReportYtDlpTooOld();
		Assert.Equal([false, false], reports);
	}

	[Fact]
	public async Task SystemYtDlpThatIsTooOldIsReportedWithoutAnUpdate()
	{
		runner.Install(searchPath.Add("yt-dlp"), "2025.09.26\n");
		manager.ApplySettings(ToolSettings.Default with { YtDlp = YtDlpSource.System });
		await Check();
		var reports = new List<bool>();
		manager.YtDlpTooOld += reports.Add;

		tools.ReportYtDlpTooOld();

		Assert.Equal([false], reports);
		Assert.Equal(new ToolStatus(ToolState.TooOld, "2025.09.26"), manager.Status.YtDlp);
	}

	[Theory]
	[InlineData("linux", Architecture.X64, false, "yt-dlp_linux")]
	[InlineData("linux", Architecture.Arm64, false, "yt-dlp_linux_aarch64")]
	[InlineData("linux", Architecture.X64, true, "yt-dlp_musllinux")]
	[InlineData("linux", Architecture.Arm64, true, "yt-dlp_musllinux_aarch64")]
	[InlineData("windows", Architecture.X64, false, "yt-dlp.exe")]
	[InlineData("windows", Architecture.Arm64, false, "yt-dlp_arm64.exe")]
	[InlineData("osx", Architecture.X64, false, "yt-dlp_macos")]
	[InlineData("osx", Architecture.Arm64, false, "yt-dlp_macos")]
	[InlineData("linux", Architecture.Arm, false, null)]
	[InlineData("freebsd", Architecture.X64, false, null)]
	public void EachPlatformGetsItsOfficialProgram(string system, Architecture architecture, bool musl, string? asset) =>
		Assert.Equal(asset, ManagedYtDlp.AssetFor(OSPlatform.Create(system.ToUpperInvariant()), architecture, musl));

	[Fact]
	public void ProgramForWindowsKeepsItsEnding() =>
		Assert.Equal(Path.Combine(directory, "yt-dlp.exe"), new ManagedYtDlp(directory, "yt-dlp.exe").File);

	public async ValueTask DisposeAsync()
	{
		await manager.DisposeAsync();
		Directory.Delete(directory, recursive: true);
	}

	private Task Check() => manager.CheckAsync(TestContext.Current.CancellationToken);

	private static byte[] ProgramOf(string version) => Encoding.UTF8.GetBytes($"#!/bin/sh\necho {version}\n");

	private Task WriteManagedCopy(string version) =>
		File.WriteAllBytesAsync(ManagedFile, ProgramOf(version), TestContext.Current.CancellationToken);

	private static async Task Until(Func<bool> condition)
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(TimeSpan.FromSeconds(10));
		while (!condition())
			await Task.Delay(10, patience.Token);
	}
}
