using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading.Channels;
using Fossegrim.Core.Media;

namespace Fossegrim.Server.Tests;

/// <summary>Stands for YouTube and ffmpeg: knows the tracks, searches and playlists the test adds, and opens audio that is never read.</summary>
internal sealed class FakeMedia : IMediaSource, IAudioSourceFactory
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
	private static readonly string[] Hosts = ["www.youtube.com", "youtube.com", "youtu.be"];

	private readonly ConcurrentDictionary<string, Func<int, Task<IReadOnlyList<TrackInfo>>>> tracks = new();
	private readonly ConcurrentDictionary<string, MediaFailure> brokenStreams = new();
	private readonly ConcurrentDictionary<string, HeldStream> heldStreams = new();
	private readonly ConcurrentDictionary<string, string> artists = new();
	private readonly Channel<FakeAudioSource> opened = Channel.CreateUnbounded<FakeAudioSource>();
	private ImmutableList<(string Query, int MaxItems)> resolutions = [];
	private ImmutableList<TrackInfo> streamed = [];
	private ImmutableList<Uri> measured = [];
	private int openedCount;

	public string Id => "youtube";

	/// <summary>Every query that was resolved, in order.</summary>
	public IReadOnlyList<string> Resolved => [.. resolutions.Select(resolution => resolution.Query)];

	/// <summary>Every query that was resolved with the number of tracks it was allowed to give, in order.</summary>
	public IReadOnlyList<(string Query, int MaxItems)> Resolutions => resolutions;

	/// <summary>Every track a stream was asked for, in order.</summary>
	public IReadOnlyList<TrackInfo> Streamed => streamed;

	/// <summary>The address of every stream that was measured, in order.</summary>
	public IReadOnlyList<Uri> Measured => measured;

	/// <summary>How loud every stream is found to be; <c>null</c> when that cannot be found out.</summary>
	public double? Loudness { get; set; } = -9.5;

	/// <summary>How many audio sources were opened.</summary>
	public int OpenedCount => openedCount;

	/// <summary>Makes a link resolve to a track.</summary>
	public TrackInfo Add(string link, string title, TimeSpan? duration = null)
	{
		var track = new TrackInfo(Id, link, title, duration);
		tracks[link] = _ => Task.FromResult<IReadOnlyList<TrackInfo>>([track]);
		return track;
	}

	/// <summary>Makes a search term find the track of a link.</summary>
	public TrackInfo AddSearch(string term, string link, string title, TimeSpan? duration = null)
	{
		var track = new TrackInfo(Id, link, title, duration);
		tracks[term] = _ => Task.FromResult<IReadOnlyList<TrackInfo>>([track]);
		return track;
	}

	/// <summary>Makes a link resolve to as many of these tracks as it is allowed to give.</summary>
	public void AddPlaylist(string link, params TrackInfo[] entries) =>
		tracks[link] = maxItems => Task.FromResult<IReadOnlyList<TrackInfo>>([.. entries.Take(maxItems)]);

	/// <summary>A track of this source, to be part of a playlist.</summary>
	public TrackInfo Track(string link, string title, TimeSpan? duration = null) => new(Id, link, title, duration);

	/// <summary>Makes a link resolve to a track once the returned source is completed. Others wait for it, see <see cref="LookupTests"/>.</summary>
	public TaskCompletionSource Hold(string link, string title, TimeSpan? duration = null)
	{
		var track = new TrackInfo(Id, link, title, duration);
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		tracks[link] = async _ =>
		{
			await release.Task;
			return [track];
		};
		return release;
	}

	/// <summary>Makes the stream of a link fail to open.</summary>
	public void BreakStream(string link, string reason, MediaProblem problem = MediaProblem.Unavailable) =>
		brokenStreams[link] = new MediaFailure(problem, reason);

	/// <summary>Why nothing can be found or played at all; <c>null</c> while all is well.</summary>
	public MediaFailure? Outage { get; set; }

	/// <summary>From where on no track has any audio; <c>null</c> when each has it to its end.</summary>
	public TimeSpan? AudioEnd { get; set; }

	/// <summary>Makes getting the stream of a link wait, as yt-dlp that takes its time, until it is given up.</summary>
	public HeldStream HoldStream(string link) => heldStreams[link] = new HeldStream();

	/// <summary>The next audio source that was opened.</summary>
	public async Task<FakeAudioSource> NextOpened() =>
		await opened.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience);

	public bool Accepts(Uri link) => Hosts.Contains(link.Host);

	/// <summary>Whether resolving gives the stream of the first track with it, as for a link to one video.</summary>
	public bool GivesStreams { get; set; }

	public async Task<Resolution> ResolveAsync(string query, int maxItems, CancellationToken cancellationToken)
	{
		ImmutableInterlocked.Update(ref resolutions, all => all.Add((query, maxItems)));
		if (Outage is { } outage)
			throw new MediaException(outage.Problem, outage.Detail);
		if (!tracks.TryGetValue(query, out var found))
			throw new MediaException(MediaProblem.Unavailable, "This video is unavailable.");
		var result = await found(maxItems).WaitAsync(cancellationToken);
		return new Resolution(result, GivesStreams && result.Count > 0 ? StreamOf(result[0]) : null);
	}

	public async Task<StreamInfo> GetStreamAsync(TrackInfo track, CancellationToken cancellationToken)
	{
		ImmutableInterlocked.Update(ref streamed, all => all.Add(track));
		if (heldStreams.TryRemove(track.Link, out var held))
			await held.Wait(cancellationToken);
		if ((Outage ?? brokenStreams.GetValueOrDefault(track.Link)) is { } failure)
			throw new MediaException(failure.Problem, failure.Detail);
		return StreamOf(track);
	}

	/// <summary>Makes the stream of a link tell who performs it.</summary>
	public void Performs(string link, string artist) => artists[link] = artist;

	private StreamInfo StreamOf(TrackInfo track) =>
		new(new Uri($"https://stream.example/{Uri.EscapeDataString(track.Link)}"), artists.GetValueOrDefault(track.Link));

	public Task<StreamInfo> MeasureAsync(StreamInfo stream, CancellationToken cancellationToken)
	{
		ImmutableInterlocked.Update(ref measured, all => all.Add(stream.Url));
		return Task.FromResult(stream with { Loudness = Loudness });
	}

	public Task<IAudioSource> OpenAsync(StreamInfo stream, TimeSpan start, CancellationToken cancellationToken)
	{
		if (Outage is { } outage)
			throw new MediaException(outage.Problem, outage.Detail);
		if (start >= AudioEnd)
			throw new MediaException(MediaProblem.NoAudio, "ffmpeg could not read the stream.");
		var source = new FakeAudioSource(stream, start);
		Interlocked.Increment(ref openedCount);
		opened.Writer.TryWrite(source);
		return Task.FromResult<IAudioSource>(source);
	}
}

/// <summary>Getting one stream, which waits until it is given up.</summary>
internal sealed class HeldStream
{
	private readonly TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource givenUp = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>Completes once the bot asks for the stream.</summary>
	public Task Asked => asked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

	/// <summary>Completes once the bot gives it up, as it kills yt-dlp.</summary>
	public Task GivenUp => givenUp.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

	internal async Task Wait(CancellationToken cancellationToken)
	{
		asked.TrySetResult();
		try
		{
			await Task.Delay(Timeout.Infinite, cancellationToken);
		}
		finally
		{
			givenUp.TrySetResult();
		}
	}
}

/// <summary>Audio that only the audio pipeline may read.</summary>
internal sealed class FakeAudioSource(StreamInfo stream, TimeSpan start) : IAudioSource
{
	private int reads;

	public StreamInfo Stream => stream;

	public TimeSpan Start => start;

	public int Reads => reads;

	public bool IsDisposed { get; private set; }

	public int Read(Span<byte> pcm)
	{
		Interlocked.Increment(ref reads);
		pcm.Clear();
		return pcm.Length;
	}

	public void Dispose() => IsDisposed = true;
}
