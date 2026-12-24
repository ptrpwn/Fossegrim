using System.Text.RegularExpressions;
using Fossegrim.Core.Media;

namespace Fossegrim.Media;

/// <summary>What the errors of yt-dlp mean.</summary>
internal static partial class YtDlpErrors
{
	// Not "Confirm you are on the latest version": yt-dlp ends every error it did not expect with it, its own bugs too.
	private static readonly string[] TooOld =
	[
		"challenge solving failed",
		"is older than 90 days",
		// Versions before 2025.11 do not know the option for the JavaScript runtime, and fail on YouTube's player like this.
		"no such option: --js-runtimes",
		"nsig extraction failed",
		"Signature extraction failed",
	];

	/// <summary>How YouTube turns the whole server away for a while, whatever it asks for.</summary>
	private static readonly string[] Blocked =
	[
		"not a bot",
		"rate-limited",
		"try again later",
		"captcha",
		"likely being blocked",
		"The page needs to be reloaded",
		"HTTP Error 403",
		"HTTP Error 429",
	];

	/// <summary>yt-dlp does not get along with YouTube, whatever the video.</summary>
	private static readonly string[] OwnTrouble = ["please report this issue", "Requested format is not available"];

	/// <summary>What only helps those who run yt-dlp by hand, or develop it. It always comes last.</summary>
	private static readonly string[] Advice =
		[" (caused by ", "; please report this issue", " Use --", " It is recommended to use `"];

	public static bool MeanTooOld(string error) => Has(error, TooOld) || UnsupportedSolver().IsMatch(error);

	/// <param name="message">One error without its prefix.</param>
	public static MediaException Read(string message)
	{
		var problem = Has(message, Blocked) ? MediaProblem.Blocked
			: Has(message, OwnTrouble) ? MediaProblem.ToolFailed
			: message.StartsWith("Unable to download", StringComparison.Ordinal) && !WrongLink().IsMatch(message) ? MediaProblem.Unreachable
			: MediaProblem.Unavailable;
		foreach (var advice in Advice)
			if (message.IndexOf(advice, StringComparison.Ordinal) is var start and > 0)
				message = message[..start];
		return new MediaException(problem, message);
	}

	private static bool Has(string error, string[] texts) => texts.Any(text => error.Contains(text, StringComparison.Ordinal));

	[GeneratedRegex(@"Challenge solver \S+ script version \S+ is not supported")]
	private static partial Regex UnsupportedSolver();

	/// <summary>YouTube answers like this when there is nothing at a link: 400 for a playlist, 404 for a channel.</summary>
	[GeneratedRegex("HTTP Error 4[0-9]{2}")]
	private static partial Regex WrongLink();
}
