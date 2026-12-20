using System.Globalization;
using System.Text.RegularExpressions;

namespace Fossegrim.Media;

/// <summary>
/// Makes every track equally loud, as ffmpeg filters. What is measured is how loud a whole track sounds (EBU R 128), not its
/// highest peak: nearly all music peaks at full scale, however loud it sounds. One gain for the whole track keeps its quiet
/// and its loud parts apart, and a limiter catches the peaks that it would lift too far.
/// </summary>
internal static partial class TrackLoudness
{
	/// <summary>How loud every track becomes, in LUFS. YouTube and Spotify aim at the same.</summary>
	private const double Target = -14;

	/// <summary>No peak is higher, in dB below full scale.</summary>
	private const double Ceiling = -1;

	/// <summary>The most a track is turned up, in dB, so that one with hardly any sound does not become noise.</summary>
	private const double MaxGain = 20;

	// What is measured has to be what is played, so both begin with it.
	private const string Format = "aresample=48000,aformat=channel_layouts=stereo";

	/// <summary>The filter that measures. It writes the result to the log once it has heard everything.</summary>
	public const string Meter = Format + ",ebur128=framelog=verbose";

	/// <summary>The filter for a track of this loudness.</summary>
	/// <param name="loudness">
	/// In LUFS; <c>null</c> when it is not known, as for a live stream. Then the filter listens and turns the gain while it
	/// plays, which takes more of the processor and levels quiet and loud parts of a track as well.
	/// </param>
	public static string FilterFor(double? loudness) => loudness is { } known
		? string.Create(CultureInfo.InvariantCulture,
			$"{Format},volume={Math.Min(Target - known, MaxGain):0.0}dB,alimiter=limit={Ceiling}dB:level=0")
		: string.Create(CultureInfo.InvariantCulture, $"{Format},loudnorm=I={Target}:TP={Ceiling}:LRA=20");

	/// <summary>What <see cref="Meter"/> found, from what ffmpeg wrote to its log; <c>null</c> when it is not there.</summary>
	public static double? Read(string log) => Integrated().Matches(log) is [.., var last]
		? double.Parse(last.Groups[1].Value, CultureInfo.InvariantCulture)
		: null;

	// "    I:         -12.4 LUFS" in the summary at the end.
	[GeneratedRegex(@"^\s+I:\s+(-?\d+(?:\.\d+)?) LUFS", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
	private static partial Regex Integrated();
}
