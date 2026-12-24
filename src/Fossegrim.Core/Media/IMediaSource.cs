namespace Fossegrim.Core.Media;

/// <summary>
/// Port: one place music comes from, such as YouTube. The core asks the first source that accepts a link, and the
/// first source of all for a search term.
/// </summary>
public interface IMediaSource
{
	/// <summary>Stays the same across versions, because stored tracks name their source by it.</summary>
	string Id { get; }

	/// <summary>Whether the link points to a host of this source. Every other link is refused.</summary>
	bool Accepts(Uri link);

	/// <summary>
	/// The tracks a query stands for, at most <paramref name="maxItems"/>: one for a link to a track, those of a playlist,
	/// or the first results of a search term. Takes its time.
	/// </summary>
	/// <param name="query">A link the source accepts, or a search term (see <see cref="MediaSources.IsLink"/>).</param>
	/// <exception cref="MediaException">Nothing could be found, or the source did not answer in time.</exception>
	Task<Resolution> ResolveAsync(string query, int maxItems, CancellationToken cancellationToken);

	/// <summary>Where the audio of a track can be read right now. Called right before it plays, since such addresses expire.</summary>
	/// <exception cref="MediaException">The track cannot be played.</exception>
	Task<StreamInfo> GetStreamAsync(TrackInfo track, CancellationToken cancellationToken);
}

/// <summary>What a media source found for a query.</summary>
/// <param name="Stream">
/// Where the audio of the first track can be read, if the source learned that on the way. A track that plays at once then
/// starts without asking the source a second time, which takes seconds.
/// </param>
public sealed record Resolution(IReadOnlyList<TrackInfo> Tracks, StreamInfo? Stream = null);

/// <summary>What is known of a track before it plays.</summary>
/// <param name="Source">The <see cref="IMediaSource.Id"/> of the source that found it.</param>
/// <param name="Link">The page of the track, from which its stream is found again.</param>
/// <param name="Duration"><c>null</c> when it is not known, as for live streams.</param>
public sealed record TrackInfo(string Source, string Link, string Title, TimeSpan? Duration)
{
	/// <summary>
	/// Who performs the track, when the source knows it already and the title does not say it. Not stored: the
	/// <see cref="StreamInfo"/> tells it again.
	/// </summary>
	public string? Artist { get; init; }
}

/// <summary>Where the audio of a track can be read for a short while.</summary>
/// <param name="Artist">
/// See <see cref="TrackInfo.Artist"/>. Sources often learn it only here: a search or a playlist tells no more than the titles.
/// </param>
/// <param name="Loudness">
/// How loud the whole track sounds, in LUFS; <c>null</c> while that is not known. See <see cref="IAudioSourceFactory.MeasureAsync"/>.
/// </param>
public sealed record StreamInfo(Uri Url, string? Artist = null, double? Loudness = null);

/// <summary>A media source or the audio of a track failed.</summary>
/// <param name="message">Says why in English, for the log and the app. Users read in chat what the problem stands for.</param>
public sealed class MediaException(MediaProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
	public MediaProblem Problem { get; } = problem;
}

/// <summary>What kind of failure it was. It decides what users read in chat.</summary>
public enum MediaProblem
{
	/// <summary>A search or a link found nothing.</summary>
	NothingFound,

	/// <summary>The source refused the track and said why in its own words, such as "Private video".</summary>
	Unavailable,

	/// <summary>The link or the source of a track can no longer be played.</summary>
	NotPlayable,

	/// <summary>The source turns the whole server away for now, whatever it asks for.</summary>
	Blocked,

	/// <summary>The source did not answer.</summary>
	Unreachable,

	/// <summary>yt-dlp is too old for YouTube.</summary>
	ToolTooOld,

	/// <summary>yt-dlp or ffmpeg did not start, did not answer in time, or gave no usable answer.</summary>
	ToolFailed,

	/// <summary>No audio could be read from the stream.</summary>
	NoAudio,

	/// <summary>The stream broke off while it played.</summary>
	StreamBroke,

	/// <summary>Anything else.</summary>
	Unexpected,
}

/// <summary>Why a track could not be found or played.</summary>
/// <param name="Detail">
/// In English, for the log and the app. Of <see cref="MediaProblem.Unavailable"/> and <see cref="MediaProblem.Blocked"/>, the
/// words of the source.
/// </param>
public sealed record MediaFailure(MediaProblem Problem, string Detail)
{
	/// <summary>Whether the reason lies in this track alone, so that others may well be played.</summary>
	public bool IsOfTheTrack => Problem is MediaProblem.NothingFound or MediaProblem.Unavailable or MediaProblem.NotPlayable;

	public static MediaFailure Of(Exception exception) => exception is MediaException media
		? new(media.Problem, media.Message)
		: new(MediaProblem.Unexpected, $"Unexpected error ({exception.GetType().Name}).");
}
