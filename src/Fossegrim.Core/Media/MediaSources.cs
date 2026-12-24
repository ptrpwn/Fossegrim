using System.Text.RegularExpressions;

namespace Fossegrim.Core.Media;

/// <summary>All media sources, in the order they are asked.</summary>
public sealed partial class MediaSources(IEnumerable<IMediaSource> sources)
{
	/// <summary>Longer queries are refused without asking any source.</summary>
	public const int MaxQueryLength = 2048;

	/// <summary>
	/// How many things that were added or searched for are looked up at a time, of all bots together. Each takes yt-dlp and
	/// its JavaScript runtime some 400 MB for a few seconds, and nobody notices when the tenth link waits a little.
	/// </summary>
	private const int MaxLookups = 2;

	private readonly IReadOnlyList<IMediaSource> all = sources.ToList();

	private readonly SemaphoreSlim lookups = new(MaxLookups);

	// One more than the lookups may take, so that what plays next never waits for all that was added.
	private readonly SemaphoreSlim everything = new(MaxLookups + 1);

	/// <summary>
	/// The source that plays a query: for a link, the first source that accepts it; for a search term, the first source.
	/// </summary>
	internal Result<SourceOfQuery> Find(string query)
	{
		var trimmed = query.Trim();
		if (trimmed.Length is 0 or > MaxQueryLength)
			return Refusal.LinkNotAllowed;
		if (!IsLink(trimmed))
			return all.Count > 0 ? new SourceOfQuery(all[0], trimmed, IsSearch: true) : Refusal.LinkNotAllowed;
		if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var link)
			|| (link.Scheme != Uri.UriSchemeHttp && link.Scheme != Uri.UriSchemeHttps))
			return Refusal.LinkNotAllowed;
		foreach (var source in all)
			if (source.Accepts(link))
				return new SourceOfQuery(source, trimmed, IsSearch: false);
		return Refusal.LinkNotAllowed;
	}

	/// <summary>
	/// Whether a query is meant as a link: it begins with a scheme and <c>://</c>. Every other query is a search term,
	/// also one such as <c>javascript:alert(1)</c> or <c>/etc/passwd</c>, since it is only ever searched for.
	/// </summary>
	public static bool IsLink(string query) => LinkStart().IsMatch(query);

	/// <summary>The source that found a track; <c>null</c> when that source is gone.</summary>
	internal IMediaSource? Of(TrackInfo track) => all.FirstOrDefault(source => source.Id == track.Source);

	/// <summary>Completes once a source may be asked something: in the order of the calls, but what music waits for goes first.</summary>
	/// <param name="playsNext">Whether music waits for it.</param>
	/// <returns>To be disposed when the source has answered.</returns>
	internal async Task<IDisposable> Turn(bool playsNext, CancellationToken cancellationToken)
	{
		if (!playsNext)
			await lookups.WaitAsync(cancellationToken);
		try
		{
			await everything.WaitAsync(cancellationToken);
		}
		catch
		{
			if (!playsNext)
				lookups.Release();
			throw;
		}
		return new TakenTurn(everything, playsNext ? null : lookups);
	}

	private sealed class TakenTurn(SemaphoreSlim everything, SemaphoreSlim? lookups) : IDisposable
	{
		public void Dispose()
		{
			everything.Release();
			lookups?.Release();
		}
	}

	[GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*://")]
	private static partial Regex LinkStart();
}

/// <param name="Query">The query as it is given to the source.</param>
/// <param name="IsSearch">Whether the query is a search term, of which only the first result is used.</param>
internal sealed record SourceOfQuery(IMediaSource Source, string Query, bool IsSearch);
