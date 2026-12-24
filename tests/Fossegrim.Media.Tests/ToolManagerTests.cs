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
		// A copy answers with its version once it is in place, as the real program would.
		runner.Install(directory, request => File.Exists(request.FileName)
			&& Encoding.UTF8.GetString(File.ReadAllBytes(request.FileName)).Split("echo ") is [_, var version]
				? new ProcessResult(0, version, "")
				: throw new Core.Media.MediaException(Core.Media.MediaProblem.ToolFailed, "yt-dlp could not be started"));
		manager = new ToolManager(runner, new GitHubReleases(gitHub, clock), searchPath,
			new ManagedYtDlp(directory, new YtDlpArchive(FakeGitHub.Archive, FakeGitHub.Program)), tools, clock, log);
	}

	/// <summary>The copy of the version that GitHub has.</summary>
	private string ManagedFile => ManagedFileOf(Version);

	/// <summary>What servers before 1.4.1 kept.</summary>
	private string SingleFile => Path.Combine(directory, "yt-dlp");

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
	public async Task OfficialReleaseIsDownloadedAndUnpackedIntoTheToolDirectory()
	{
		gitHub.Release(Version, Program);

		await Check();

		Assert.Equal(Program, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
		Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(ManagedFile)!, "_internal", "base_library.zip")));
		if (!OperatingSystem.IsWindows())
			Assert.True(File.GetUnixFileMode(ManagedFile).HasFlag(UnixFileMode.UserExecute));
		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
		Assert.Equal(ManagedFile, tools.YtDlp);
		Assert.Equal(
			[FakeGitHub.LatestRelease,
				$"https://github.com/yt-dlp/yt-dlp/releases/download/{Version}/SHA2-256SUMS",
				$"https://github.com/yt-dlp/yt-dlp/releases/download/{Version}/yt-dlp_linux.zip"],
			gitHub.RequestedAddresses);
		Assert.Equal([$"yt-dlp-{Version}"], Copies());
		// There was none before it.
		Assert.Contains($"yt-dlp {Version} was downloaded", log.Messages);
	}

	[Fact]
	public async Task DownloadWithAnotherChecksumIsRejected()
	{
		// The recorded checksum belongs to the real archive, not to the few bytes served here.
		gitHub.Release(Version, Program, FakeGitHub.RecordedChecksums);

		await Check();

		Assert.Empty(Copies());
		Assert.Equal(new ToolStatus(ToolState.Missing, null), manager.Status.YtDlp);
	}

	[Fact]
	public async Task ReleaseWithoutAChecksumForTheArchiveIsRejected()
	{
		gitHub.Release(Version, Program, FakeGitHub.RecordedChecksums.Replace("  yt-dlp_linux.zip\n", "  yt-dlp_linux_old.zip\n"));

		await Check();

		Assert.Empty(Copies());
		Assert.DoesNotContain($"https://github.com/yt-dlp/yt-dlp/releases/download/{Version}/yt-dlp_linux.zip", gitHub.RequestedAddresses);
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

	/// <summary>A lookup may still run with the older one. So that is removed with the next check, a day later.</summary>
	[Fact]
	public async Task OlderCopyIsReplaced()
	{
		await WriteManagedCopy("2026.10.26");
		gitHub.Release(Version, Program);

		await Check();

		Assert.Equal(ManagedFile, tools.YtDlp);
		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
		Assert.Contains($"yt-dlp {Version} was downloaded, in place of 2026.10.26", log.Messages);
		Assert.Equal(["yt-dlp-2026.10.26", $"yt-dlp-{Version}"], Copies());

		await Check();

		Assert.Equal([$"yt-dlp-{Version}"], Copies());
	}

	[Fact]
	public async Task CopyStaysWhenGitHubCannotBeReached()
	{
		await WriteManagedCopy("2026.10.26");

		await Check();

		Assert.Equal(["yt-dlp-2026.10.26"], Copies());
		Assert.Equal(new ToolStatus(ToolState.Found, "2026.10.26"), manager.Status.YtDlp);
		Assert.Equal(ManagedFileOf("2026.10.26"), tools.YtDlp);
	}

	/// <summary>Servers before 1.4.1 kept the program as one file, which starts more slowly.</summary>
	[Theory]
	[InlineData(Version)]
	[InlineData("2026.10.26")]
	public async Task SingleFileOfAnEarlierServerIsUsedUntilItIsReplaced(string version)
	{
		await File.WriteAllBytesAsync(SingleFile, ProgramOf(version), TestContext.Current.CancellationToken);
		await Check();
		Assert.Equal(new ToolStatus(ToolState.Found, version), manager.Status.YtDlp);
		Assert.Equal(SingleFile, tools.YtDlp);

		gitHub.Release(Version, Program);
		await Check();

		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
		Assert.Equal(ManagedFile, tools.YtDlp);
		Assert.Equal(["yt-dlp", $"yt-dlp-{Version}"], Copies());
		await Check();
		Assert.Equal([$"yt-dlp-{Version}"], Copies());
	}

	/// <summary>Such as one that needs a newer system.</summary>
	[Fact]
	public async Task VersionThatDoesNotRunHereIsNotUsed()
	{
		await WriteManagedCopy("2026.10.26");
		gitHub.Release(Version, "nothing that runs"u8.ToArray());

		await Check();

		Assert.Equal(ManagedFileOf("2026.10.26"), tools.YtDlp);
		Assert.Equal(new ToolStatus(ToolState.Found, "2026.10.26"), manager.Status.YtDlp);
		Assert.Equal(["yt-dlp-2026.10.26"], Copies());
		Assert.Contains($"yt-dlp {Version} was downloaded, but does not run on this system", log.Messages);
	}

	/// <summary>The server may be stopped at any moment of a download. What is unpacked by half may still seem to run.</summary>
	[Fact]
	public async Task WhatAnInterruptedDownloadLeftIsRemoved()
	{
		await WriteManagedCopy("2026.10.26");
		await File.WriteAllTextAsync(Path.Combine(directory, "yt-dlp_linux.zip.download"), "half", TestContext.Current.CancellationToken);
		Directory.CreateDirectory(Path.Combine(directory, "yt-dlp.unpacking"));
		await File.WriteAllBytesAsync(Path.Combine(directory, "yt-dlp.unpacking", "yt-dlp_linux"), Program, TestContext.Current.CancellationToken);

		await Check();

		Assert.Equal(["yt-dlp-2026.10.26"], Copies());
		Assert.Equal(ManagedFileOf("2026.10.26"), tools.YtDlp);
	}

	/// <summary>After a power cut, files may be there without their content.</summary>
	[Fact]
	public async Task CopyThatDoesNotRunAnyMoreIsDownloadedAgain()
	{
		await WriteManagedCopy(Version);
		await File.WriteAllBytesAsync(ManagedFile, [], TestContext.Current.CancellationToken);
		gitHub.Release(Version, Program);

		await Check();

		Assert.Equal(new ToolStatus(ToolState.Found, Version), manager.Status.YtDlp);
		Assert.Equal(Program, await File.ReadAllBytesAsync(ManagedFile, TestContext.Current.CancellationToken));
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

		Assert.Equal(next, await File.ReadAllBytesAsync(ManagedFileOf("2026.12.01"), TestContext.Current.CancellationToken));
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
	[InlineData("linux", Architecture.X64, false, "yt-dlp_linux.zip", "yt-dlp_linux")]
	[InlineData("linux", Architecture.Arm64, false, "yt-dlp_linux_aarch64.zip", "yt-dlp_linux_aarch64")]
	[InlineData("linux", Architecture.X64, true, "yt-dlp_musllinux.zip", "yt-dlp_musllinux")]
	[InlineData("linux", Architecture.Arm64, true, "yt-dlp_musllinux_aarch64.zip", "yt-dlp_musllinux_aarch64")]
	[InlineData("windows", Architecture.X64, false, "yt-dlp_win.zip", "yt-dlp.exe")]
	[InlineData("windows", Architecture.Arm64, false, "yt-dlp_win_arm64.zip", "yt-dlp_arm64.exe")]
	[InlineData("osx", Architecture.X64, false, "yt-dlp_macos.zip", "yt-dlp_macos")]
	[InlineData("osx", Architecture.Arm64, false, "yt-dlp_macos.zip", "yt-dlp_macos")]
	public void EachPlatformGetsItsOfficialProgram(string system, Architecture architecture, bool musl, string asset, string program)
	{
		Assert.Equal(new YtDlpArchive(asset, program), ManagedYtDlp.OfficialFor(OSPlatform.Create(system.ToUpperInvariant()), architecture, musl));
		Assert.Contains($"  {asset}\n", FakeGitHub.RecordedChecksums, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("linux", Architecture.Arm)]
	[InlineData("freebsd", Architecture.X64)]
	public void OtherPlatformsHaveNone(string system, Architecture architecture) =>
		Assert.Null(ManagedYtDlp.OfficialFor(OSPlatform.Create(system.ToUpperInvariant()), architecture, false));

	public async ValueTask DisposeAsync()
	{
		await manager.DisposeAsync();
		Directory.Delete(directory, recursive: true);
	}

	private Task Check() => manager.CheckAsync(TestContext.Current.CancellationToken);

	private static byte[] ProgramOf(string version) => Encoding.UTF8.GetBytes($"#!/bin/sh\necho {version}\n");

	private string ManagedFileOf(string version) => Path.Combine(directory, $"yt-dlp-{version}", FakeGitHub.Program);

	private Task WriteManagedCopy(string version)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(ManagedFileOf(version))!);
		return File.WriteAllBytesAsync(ManagedFileOf(version), ProgramOf(version), TestContext.Current.CancellationToken);
	}

	/// <summary>The names of everything in the tool directory.</summary>
	private IEnumerable<string?> Copies() => Directory.GetFileSystemEntries(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal);

	private static async Task Until(Func<bool> condition)
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(TimeSpan.FromSeconds(10));
		while (!condition())
			await Task.Delay(10, patience.Token);
	}
}
