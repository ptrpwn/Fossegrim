using System.Diagnostics.CodeAnalysis;

namespace Fossegrim.Media;

/// <summary>
/// Where the external programs are: a path, or a name that is looked up on the search path. The tool checks change
/// them while the server runs; every call of a program uses what is set at its start.
/// </summary>
public sealed class MediaTools
{
	private volatile Paths current;

	// Completed once the paths are what the first check found. Without checks they count from the start.
	private volatile TaskCompletionSource known = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <param name="Deno">The JavaScript runtime for yt-dlp; <c>null</c> when there is none that works.</param>
	public MediaTools(string YtDlp = "yt-dlp", string Ffmpeg = "ffmpeg", string? Deno = null) =>
		Use(YtDlp, Ffmpeg, Deno);

	public string YtDlp => current.YtDlp;

	public string Ffmpeg => current.Ffmpeg;

	public string? Deno => current.Deno;

	/// <summary>yt-dlp failed with an error that means it is too old for YouTube.</summary>
	public event Action? YtDlpTooOld;

	/// <summary>A call of yt-dlp succeeded.</summary>
	public event Action? YtDlpWorked;

	/// <summary>What every call of yt-dlp starts with: the JavaScript runtime it shall use, if there is one.</summary>
	internal IReadOnlyList<string> YtDlpOptions => current.Deno is { } deno ? ["--js-runtimes", $"deno:{deno}"] : [];

	/// <summary>
	/// Waits for the first check after the start. The bots are often back on their servers before it is done, and without
	/// the right paths they would skip one track after the other.
	/// </summary>
	internal Task UntilKnown(CancellationToken cancellationToken) => known.Task.WaitAsync(cancellationToken);

	/// <summary>A check will follow that finds the paths.</summary>
	internal void ExpectCheck() => known = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>The check has ended, whether it found everything or not.</summary>
	internal void EndCheck() => known.TrySetResult();

	[MemberNotNull(nameof(current))]
	internal void Use(string ytDlp, string ffmpeg, string? deno)
	{
		current = new Paths(ytDlp, ffmpeg, deno);
		known.TrySetResult();
	}

	internal void ReportYtDlpTooOld() => YtDlpTooOld?.Invoke();

	internal void ReportYtDlpWorked() => YtDlpWorked?.Invoke();

	private sealed record Paths(string YtDlp, string Ffmpeg, string? Deno);
}
