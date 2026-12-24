using System.IO.Compression;
using System.Text.RegularExpressions;
using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;
using Fossegrim.Media.Processes;
using Microsoft.Extensions.Logging;

namespace Fossegrim.Media.Tools;

/// <summary>
/// Finds yt-dlp, ffmpeg and Deno, keeps the server's own yt-dlp up to date, and tells <see cref="MediaTools"/> what to
/// use. Checks on start, once a day, soon again while there is no yt-dlp, when the settings change, and at once when
/// yt-dlp turns out to be too old.
/// </summary>
public sealed partial class ToolManager : IMediaToolSwitch, IAsyncDisposable
{
	public static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

	/// <summary>The time until the next check while there is no yt-dlp, without which the bots can play nothing.</summary>
	public static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(10);

	/// <summary>The oldest Deno that yt-dlp takes.</summary>
	public static readonly Version MinimumDeno = new(2, 3, 0);

	private static readonly string[] YtDlpVersionArguments = ["--ignore-config", "--version"];

	private static readonly ProcessLimits VersionLimits = new(TimeSpan.FromSeconds(30), 64 * 1024, 16 * 1024);

	private readonly IProcessRunner runner;
	private readonly GitHubReleases releases;
	private readonly ISearchPath searchPath;
	private readonly ManagedYtDlp managed;
	private readonly MediaTools tools;
	private readonly TimeProvider time;
	private readonly ILogger<ToolManager> logger;

	private readonly Lock gate = new();
	private readonly SemaphoreSlim checking = new(1, 1);
	private readonly CancellationTokenSource stopping = new();
	private ToolsStatus status = ToolsStatus.Checking;
	private ToolSettings settings = ToolSettings.Default;
	private TaskCompletionSource wake = NewWake();
	private Task? loop;

	public ToolManager(IProcessRunner runner, GitHubReleases releases, ISearchPath searchPath, ManagedYtDlp managed,
		MediaTools tools, TimeProvider time, ILogger<ToolManager> logger)
	{
		this.runner = runner;
		this.releases = releases;
		this.searchPath = searchPath;
		this.managed = managed;
		this.tools = tools;
		this.time = time;
		this.logger = logger;
		tools.YtDlpTooOld += OnYtDlpTooOld;
		tools.YtDlpWorked += OnYtDlpWorked;
		tools.ExpectCheck();
	}

	public ToolsStatus Status
	{
		get
		{
			lock (gate)
				return status;
		}
	}

	/// <summary>
	/// yt-dlp has just turned out to be too old for YouTube. Raised once until another version is found or a call of it
	/// succeeds; tells whether the server tries to update it now.
	/// </summary>
	public event Action<bool>? YtDlpTooOld;

	/// <summary>Takes effect with the next check, which starts at once if the checks run.</summary>
	public void ApplySettings(ToolSettings changed)
	{
		lock (gate)
		{
			if (changed == settings)
				return;
			settings = changed;
		}
		Wake();
	}

	/// <summary>Starts the checks in the background.</summary>
	public void Start() => loop ??= Task.Run(() => RunAsync(stopping.Token));

	/// <summary>One check now. Never runs at the same time as another.</summary>
	public async Task CheckAsync(CancellationToken cancellationToken)
	{
		await checking.WaitAsync(cancellationToken);
		try
		{
			ToolSettings current;
			lock (gate)
				current = settings;
			var ffmpeg = await FindAsync(null, "ffmpeg", ["-version"], FfmpegVersion(), cancellationToken);
			var deno = Usable(await FindAsync(current.DenoPath, "deno", ["--version"], DenoVersion(), cancellationToken));
			var ytDlp = current.YtDlp == YtDlpSource.System
				? await FindAsync(current.YtDlpPath, "yt-dlp", YtDlpVersionArguments, YtDlpVersion(), cancellationToken)
				: await ManagedAsync(current.YtDlpUpdates, Use, cancellationToken);
			Use(ytDlp);
			Report(ytDlp.Status, ffmpeg.Status, deno.Status);

			// Without any, the calls fail and say so. They never run another one than what the settings say.
			void Use(Found found) => tools.Use(found.Path ?? managed.SingleFile, ffmpeg.Path ?? "ffmpeg",
				deno.Status.State == ToolState.Found ? deno.Path : null);
		}
		finally
		{
			tools.EndCheck();
			checking.Release();
		}
	}

	/// <summary>Ends the checks; one that runs is given up.</summary>
	public async Task StopAsync()
	{
		await stopping.CancelAsync();
		if (loop is not null)
			await loop;
	}

	/// <summary>May be called more than once. The token source has no timer, so it is left to the garbage collector.</summary>
	public async ValueTask DisposeAsync()
	{
		tools.YtDlpTooOld -= OnYtDlpTooOld;
		tools.YtDlpWorked -= OnYtDlpWorked;
		await StopAsync();
	}

	private async Task RunAsync(CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			// All are set up before the check, so that what happens during it leads to the next one.
			Task woken;
			lock (gate)
				woken = wake.Task;
			using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			var nextDay = Task.Delay(CheckInterval, time, waiting.Token);
			var soon = Task.Delay(RetryInterval, time, waiting.Token);
			try
			{
				await CheckAsync(cancellationToken);
				await Task.WhenAny(Status.YtDlp.State == ToolState.Missing ? soon : nextDay, woken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				return;
			}
			catch (Exception e)
			{
				LogCheckFailed(e);
				await Task.WhenAny(nextDay, woken);
			}
			finally
			{
				await waiting.CancelAsync();
			}
		}
	}

	private void Wake()
	{
		TaskCompletionSource woken;
		lock (gate)
		{
			woken = wake;
			wake = NewWake();
		}
		woken.TrySetResult();
	}

	private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	private void OnYtDlpTooOld()
	{
		bool updating;
		string? version;
		lock (gate)
		{
			// Before the first check it is not known which yt-dlp failed.
			if (status.YtDlp.State is not ToolState.Found)
				return;
			status = status with { YtDlp = status.YtDlp with { State = ToolState.TooOld } };
			version = status.YtDlp.Version;
			updating = settings is { YtDlp: YtDlpSource.Managed, YtDlpUpdates: true };
		}
		LogTooOld(version);
		YtDlpTooOld?.Invoke(updating);
		if (updating)
			Wake();
	}

	/// <summary>yt-dlp that was too old is fine again once a call of it has succeeded.</summary>
	private void OnYtDlpWorked()
	{
		string? version;
		lock (gate)
		{
			if (status.YtDlp.State is not ToolState.TooOld)
				return;
			status = status with { YtDlp = status.YtDlp with { State = ToolState.Found } };
			version = status.YtDlp.Version;
		}
		LogWorksAgain(version);
	}

	/// <summary>yt-dlp stays too old as long as its version is the same and no call of it succeeds.</summary>
	private void Report(ToolStatus ytDlp, ToolStatus ffmpeg, ToolStatus deno)
	{
		ToolsStatus before;
		ToolsStatus after;
		lock (gate)
		{
			before = status;
			if (before.YtDlp.State == ToolState.TooOld && ytDlp.State == ToolState.Found && ytDlp.Version == before.YtDlp.Version)
				ytDlp = before.YtDlp;
			status = after = new ToolsStatus(ytDlp, ffmpeg, deno);
		}
		LogIfChanged("yt-dlp", before.YtDlp, after.YtDlp);
		LogIfChanged("ffmpeg", before.Ffmpeg, after.Ffmpeg);
		LogIfChanged("Deno", before.Deno, after.Deno);
	}

	/// <param name="use">Takes the version that is here, so that nothing waits for GitHub and a download.</param>
	private async Task<Found> ManagedAsync(bool updates, Action<Found> use, CancellationToken cancellationToken)
	{
		if (managed.Official is not { } official)
		{
			LogNoOfficialProgram();
			return new Found(null, ToolStatus.Missing);
		}
		var installed = new Found(null, ToolStatus.Missing);
		if (managed.Latest is { } latest)
			installed = await ProbeAsync(latest, YtDlpVersionArguments, YtDlpVersion(), cancellationToken);
		// Whatever ran with a version before it has ended since the last check.
		if (installed.Path is not null)
			managed.RemoveAllBut(installed.Path);
		if (!updates)
			return installed;
		if (installed.Path is not null)
			use(installed);
		try
		{
			return await UpdateAsync(official, installed, cancellationToken) ?? installed;
		}
		catch (Exception e) when (e is ToolDownloadException or IOException or UnauthorizedAccessException or InvalidDataException)
		{
			LogUpdateFailed(e.Message);
			return installed;
		}
	}

	/// <summary>Gets the latest release, unless it is here already.</summary>
	/// <returns><c>null</c> when what is installed stays.</returns>
	private async Task<Found?> UpdateAsync(YtDlpArchive official, Found installed, CancellationToken cancellationToken)
	{
		var release = await releases.LatestAsync(cancellationToken);
		var program = managed.ProgramOf(release.Version);
		if (installed.Path == program)
			return null;
		var expected = await releases.ChecksumAsync(release, official.Asset, cancellationToken);
		Directory.CreateDirectory(managed.Folder);
		var download = Path.Combine(managed.Folder, official.Asset + ".download");
		var folder = managed.FolderOf(release.Version);
		try
		{
			var actual = await releases.DownloadAsync(release, official.Asset, download, cancellationToken);
			if (actual != expected)
			{
				LogChecksumMismatch(release.Version, official.Asset);
				return null;
			}
			Remove(managed.Unpacking);
			await ZipFile.ExtractToDirectoryAsync(download, managed.Unpacking, cancellationToken);
			// Only a version that is complete ever has its name.
			Remove(folder);
			Directory.Move(managed.Unpacking, folder);
		}
		finally
		{
			File.Delete(download);
		}
		var found = await ProbeAsync(program, YtDlpVersionArguments, YtDlpVersion(), cancellationToken);
		if (found.Path is null)
		{
			// Such as one that needs a newer system than this. The one before it goes on.
			Remove(folder);
			LogDoesNotRun(release.Version);
			return null;
		}
		if (installed.Status.Version is not { } before)
			LogDownloaded(release.Version);
		else
			LogUpdated(release.Version, before);
		return found;
	}

	private static void Remove(string folder)
	{
		if (Directory.Exists(folder))
			Directory.Delete(folder, recursive: true);
	}

	/// <summary>
	/// A Deno is used only when its version is known to be new enough. One whose version cannot be read counts as missing.
	/// </summary>
	private Found Usable(Found deno)
	{
		if (deno.Status.State != ToolState.Found)
			return deno;
		if (!System.Version.TryParse(deno.Status.Version, out var version))
		{
			LogDenoVersionUnknown(deno.Path!);
			return new Found(null, ToolStatus.Missing);
		}
		return version < MinimumDeno ? deno with { Status = deno.Status with { State = ToolState.TooOld } } : deno;
	}

	/// <param name="path">What the Owner set, or <c>null</c> to look on the search path.</param>
	private async Task<Found> FindAsync(string? path, string name, string[] arguments, Regex version,
		CancellationToken cancellationToken) =>
		(path ?? searchPath.Find(name)) is { } found
			? await ProbeAsync(found, arguments, version, cancellationToken)
			: new Found(null, ToolStatus.Missing);

	/// <summary>Runs the program to ask for its version. One that does not run or does not answer is missing.</summary>
	private async Task<Found> ProbeAsync(string path, string[] arguments, Regex version, CancellationToken cancellationToken)
	{
		ProcessResult result;
		try
		{
			result = await runner.RunAsync(new ProcessRequest(path, arguments), VersionLimits, cancellationToken);
		}
		catch (MediaException e)
		{
			LogProbeFailed(path, e.Message);
			return new Found(null, ToolStatus.Missing);
		}
		if (result.ExitCode != 0)
		{
			LogProbeFailed(path, $"exit code {result.ExitCode}");
			return new Found(null, ToolStatus.Missing);
		}
		var match = version.Match(result.Output);
		return new Found(path, new ToolStatus(ToolState.Found, match.Success ? match.Groups["version"].Value : null));
	}

	private void LogIfChanged(string tool, ToolStatus before, ToolStatus after)
	{
		if (before == after)
			return;
		if (after.State == ToolState.Found)
			LogFound(tool, after.Version);
		else if (after.State == ToolState.Missing)
			LogMissing(tool);
		else if (after.State == ToolState.TooOld)
			LogToolTooOld(tool, after.Version);
	}

	// "ffmpeg version 9.1 Copyright (c) 2000-2026 the FFmpeg developers"; builds from Git have names like "N-12345-g0123abc".
	[GeneratedRegex(@"\Affmpeg version (?<version>[0-9A-Za-z.\-_+~]{1,40})")]
	private static partial Regex FfmpegVersion();

	// "deno 2.9.8 (stable, release, x86_64-unknown-linux-gnu)"
	[GeneratedRegex(@"\Adeno (?<version>\d{1,4}\.\d{1,4}\.\d{1,4})\b")]
	private static partial Regex DenoVersion();

	// "2026.11.23", or with the time for nightly builds.
	[GeneratedRegex(@"\A(?<version>\d{4}\.\d{2}\.\d{2}(\.\d{1,6})?)\s*\z")]
	private static partial Regex YtDlpVersion();

	[LoggerMessage(LogLevel.Information, "{Tool} {Version} was found")]
	private partial void LogFound(string tool, string? version);

	[LoggerMessage(LogLevel.Warning, "{Tool} was not found")]
	private partial void LogMissing(string tool);

	[LoggerMessage(LogLevel.Warning, "{Tool} {Version} is too old")]
	private partial void LogToolTooOld(string tool, string? version);

	[LoggerMessage(LogLevel.Debug, "{Program} does not run: {Reason}")]
	private partial void LogProbeFailed(string program, string reason);

	[LoggerMessage(LogLevel.Warning, "The version of {Program} cannot be read, so it is not used")]
	private partial void LogDenoVersionUnknown(string program);

	[LoggerMessage(LogLevel.Information, "yt-dlp {Version} works with YouTube again")]
	private partial void LogWorksAgain(string? version);

	[LoggerMessage(LogLevel.Warning, "yt-dlp {Version} is too old for YouTube")]
	private partial void LogTooOld(string? version);

	[LoggerMessage(LogLevel.Information, "yt-dlp {Version} was downloaded")]
	private partial void LogDownloaded(string version);

	[LoggerMessage(LogLevel.Information, "yt-dlp {Version} was downloaded, in place of {Before}")]
	private partial void LogUpdated(string version, string before);

	[LoggerMessage(LogLevel.Warning, "yt-dlp {Version} was downloaded, but does not run on this system")]
	private partial void LogDoesNotRun(string version);

	[LoggerMessage(LogLevel.Warning, "yt-dlp could not be updated: {Reason}")]
	private partial void LogUpdateFailed(string reason);

	[LoggerMessage(LogLevel.Error, "The download of {Asset} {Version} was rejected: its SHA-256 checksum is not the one the release lists")]
	private partial void LogChecksumMismatch(string version, string asset);

	[LoggerMessage(LogLevel.Warning, "There is no official yt-dlp for this system. Install one and let the server use it")]
	private partial void LogNoOfficialProgram();

	[LoggerMessage(LogLevel.Error, "The check of the tools failed")]
	private partial void LogCheckFailed(Exception exception);

	/// <param name="Path">What to run; <c>null</c> when the program is missing.</param>
	private sealed record Found(string? Path, ToolStatus Status);
}
