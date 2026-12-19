using System.Web;
using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;

namespace Fossegrim.Media;

/// <summary>Plays links to YouTube and searches on YouTube through yt-dlp. Accepts no other hosts, so that it never fetches other addresses.</summary>
public sealed class YoutubeSource(IProcessRunner runner, MediaTools tools) : IMediaSource
{
	private static readonly HashSet<string> Hosts =
		new(["youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com", "youtu.be"], StringComparer.OrdinalIgnoreCase);

	private const string TopicChannel = " - Topic";

	private static readonly string[] VideoPaths = ["/shorts/", "/live/", "/embed/"];

	private readonly YoutubeDl youtubeDl = new(runner, tools);

	public string Id => "youtube";

	public bool Accepts(Uri link) =>
		link.IsAbsoluteUri
		&& (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp)
		&& link.IsDefaultPort
		&& link.UserInfo.Length == 0
		&& Hosts.Contains(link.Host);

	/// <summary>
	/// A link to a video is one track. Any other link may be a playlist, whose first videos are the tracks. A query that
	/// is no link is searched for.
	/// </summary>
	public async Task<Resolution> ResolveAsync(string query, int maxItems, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
		if (!MediaSources.IsLink(query))
		{
			if (string.IsNullOrWhiteSpace(query))
				throw new MediaException(MediaProblem.NothingFound, "There is nothing to search for.");
			return new Resolution(EntriesOf(await youtubeDl.Search(query, maxItems, cancellationToken), maxItems));
		}
		var link = Checked(query);
		if (!IsVideo(new Uri(link)))
			return new Resolution(EntriesOf(await youtubeDl.GetPlaylist(link, maxItems, cancellationToken), maxItems));
		// Takes no longer than without the stream, and the track can start at once.
		var video = await youtubeDl.GetAudioStream(link, cancellationToken);
		if (string.IsNullOrWhiteSpace(video.title))
			throw new MediaException(MediaProblem.NothingFound, "yt-dlp found no title.");
		var page = video.webpage_url is { } found && Uri.TryCreate(found, UriKind.Absolute, out var foundLink) && Accepts(foundLink)
			? found
			: link;
		return new Resolution([new TrackInfo(Id, page, video.title, DurationOf(video)) { Artist = ArtistOf(video) }], StreamOf(video));
	}

	public async Task<StreamInfo> GetStreamAsync(TrackInfo track, CancellationToken cancellationToken)
	{
		var video = await youtubeDl.GetAudioStream(Checked(track.Link), cancellationToken);
		return StreamOf(video) ?? throw new MediaException(MediaProblem.NoAudio, "yt-dlp found no audio stream.");
	}

	private static StreamInfo? StreamOf(JsonYtdlDump video) =>
		Uri.TryCreate(video.url, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
			? new StreamInfo(url, ArtistOf(video))
			: null;

	/// <summary>
	/// Who performs the video, if its title does not say it. The videos of whole albums are called like the song alone; most
	/// others are called "artist - title" by those who made them.
	/// </summary>
	private static string? ArtistOf(JsonYtdlDump video)
	{
		List<string> artists = [.. (video.artists ?? []).OfType<string>().Select(artist => artist.Trim()).Where(artist => artist.Length > 0)];
		// YouTube makes these channels for the songs of an artist.
		if (artists.Count == 0 && video.channel is { } channel && channel.EndsWith(TopicChannel, StringComparison.Ordinal))
			artists = [channel[..^TopicChannel.Length]];
		if (artists is not [{ Length: > 0 } main, ..] || video.title is not { } title)
			return null;
		// A song may be called like its artist.
		var named = title.Length > main.Length && title.Contains(main, StringComparison.OrdinalIgnoreCase);
		return named || (title.Contains(" - ", StringComparison.Ordinal) && title != video.track) ? null : string.Join(", ", artists);
	}

	/// <summary>The videos of a search or a playlist that can be played; or the one video, if yt-dlp found one.</summary>
	private List<TrackInfo> EntriesOf(JsonYtdlDump answer, int maxItems)
	{
		if (answer._type != "playlist")
		{
			var single = TrackOf(answer, answer.webpage_url);
			return single is null ? throw new MediaException(MediaProblem.NothingFound, "yt-dlp found no title.") : [single];
		}
		return (answer.entries ?? []).Select(entry => TrackOf(entry, entry?.url)).OfType<TrackInfo>().Take(maxItems).ToList();
	}

	/// <summary><c>null</c> for anything but a video with a title, such as a channel in a playlist.</summary>
	private TrackInfo? TrackOf(JsonYtdlDump? video, string? page) =>
		video is { title: { } title } && !string.IsNullOrWhiteSpace(title)
		&& Uri.TryCreate(page, UriKind.Absolute, out var link) && Accepts(link) && IsVideo(link)
			? new TrackInfo(Id, page, title, DurationOf(video)) { Artist = ArtistOf(video) }
			: null;

	private static TimeSpan? DurationOf(JsonYtdlDump video) =>
		video.duration is > 0 and var seconds ? TimeSpan.FromSeconds(Math.Round(seconds)) : null;

	/// <summary>Whether the link stands for one video, also when it names a playlist besides.</summary>
	private static bool IsVideo(Uri link) =>
		link.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
		|| (link.AbsolutePath.Equals("/watch", StringComparison.OrdinalIgnoreCase)
			&& !string.IsNullOrEmpty(HttpUtility.ParseQueryString(link.Query)["v"]))
		|| VideoPaths.Any(path => link.AbsolutePath.StartsWith(path, StringComparison.OrdinalIgnoreCase));

	private string Checked(string query) =>
		Uri.TryCreate(query, UriKind.Absolute, out var link) && Accepts(link)
			? query
			: throw new MediaException(MediaProblem.NotPlayable, "Only YouTube links can be played.");
}
