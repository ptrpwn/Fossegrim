using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;

namespace Fossegrim.Media.Tests;

/// <summary>The YouTube source on the process seam: what it passes to yt-dlp, and how it reads what yt-dlp answers.</summary>
public sealed class YoutubeSourceTests
{
	private const string Zoo = "https://www.youtube.com/watch?v=jNQXAC9IVRw";
	private const string Playlist = "https://www.youtube.com/playlist?list=PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI";

	private readonly FakeProcessRunner runner = new();
	private readonly YoutubeSource source;

	public YoutubeSourceTests() => source = new YoutubeSource(runner, new MediaTools("/opt/yt-dlp", "/opt/ffmpeg"));

	[Theory]
	[InlineData("https://www.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("http://youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://m.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://music.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://youtu.be/jNQXAC9IVRw")]
	[InlineData("https://WWW.YouTube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://www.youtube.com:443/watch?v=jNQXAC9IVRw")]
	public void AcceptsLinksToYouTube(string link) => Assert.True(source.Accepts(new Uri(link)));

	[Theory]
	[InlineData("https://example.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://youtube.com.example.net/watch?v=jNQXAC9IVRw")]
	[InlineData("https://notyoutube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://gaming.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("ftp://www.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("file:///etc/passwd")]
	[InlineData("https://www.youtube.com:8080/watch?v=jNQXAC9IVRw")]
	[InlineData("https://user:password@www.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://127.0.0.1/watch?v=jNQXAC9IVRw")]
	public void RefusesEveryOtherLink(string link) => Assert.False(source.Accepts(new Uri(link)));

	[Fact]
	public async Task ResolvingRunsYtDlpWithoutConfigAndWithTheLinkAfterTheOptions()
	{
		runner.AnswerWith("track.json");

		await source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken);

		var (request, limits) = Assert.Single(runner.Runs);
		Assert.Equal("/opt/yt-dlp", request.FileName);
		Assert.Equal(["--ignore-config", "--no-warnings", "--no-playlist", "--format", "bestaudio/best", "--dump-single-json", "--", Zoo], request.Arguments);
		Assert.Equal(TimeSpan.FromSeconds(30), limits?.Timeout);
		Assert.True(limits?.MaxOutputBytes > 0);
		Assert.True(limits?.MaxErrorBytes > 0);
	}

	[Fact]
	public async Task ResolvingReadsTitleDurationAndPageOfTheTrack()
	{
		runner.AnswerWith("track.json");

		var (tracks, _) = await source.ResolveAsync("https://youtu.be/jNQXAC9IVRw", 1, TestContext.Current.CancellationToken);

		Assert.Equal([new TrackInfo("youtube", Zoo, "Me at the zoo", TimeSpan.FromSeconds(19))], tracks);
	}

	/// <summary>So that a track that plays at once does not wait for yt-dlp twice.</summary>
	[Fact]
	public async Task ResolvingAVideoGivesItsStreamAsWell()
	{
		runner.AnswerWith("track.json");

		var (_, stream) = await source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken);

		Assert.Contains("itag=251", stream?.Url.Query);
	}

	[Theory]
	[InlineData("file:///etc/passwd")]
	[InlineData("")]
	public async Task StreamThatIsNoWebAddressIsLeftOut(string url)
	{
		runner.AnswerWith($$"""{"title": "Zoo", "url": "{{url}}", "webpage_url": "{{Zoo}}"}""");

		var (tracks, stream) = await source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken);

		Assert.Single(tracks);
		Assert.Null(stream);
	}

	[Theory]
	[InlineData("https://example.com/video")]
	[InlineData("ftp://www.youtube.com/watch?v=jNQXAC9IVRw")]
	[InlineData("https://www.youtube.com:8080/watch?v=jNQXAC9IVRw")]
	[InlineData("https://exa mple.com/video")]
	public async Task LinkToAnotherHostNeverReachesYtDlp(string query)
	{
		await Assert.ThrowsAsync<MediaException>(() => source.ResolveAsync(query, 1, TestContext.Current.CancellationToken));

		Assert.Empty(runner.Runs);
	}

	[Fact]
	public async Task SearchTermAsksYtDlpForTheFirstResultAfterTheOptions()
	{
		runner.AnswerWith("search.json");

		await source.ResolveAsync("me at the zoo", 1, TestContext.Current.CancellationToken);

		var (request, limits) = Assert.Single(runner.Runs);
		Assert.Equal("/opt/yt-dlp", request.FileName);
		Assert.Equal(
			["--ignore-config", "--no-warnings", "--no-playlist", "--flat-playlist", "--dump-single-json", "--", "ytsearch1:me at the zoo"],
			request.Arguments);
		Assert.Equal(TimeSpan.FromSeconds(30), limits?.Timeout);
	}

	[Fact]
	public async Task SearchResultIsReadFromTheRecordedOutput()
	{
		runner.AnswerWith("search.json");

		var (tracks, _) = await source.ResolveAsync("me at the zoo", 1, TestContext.Current.CancellationToken);

		Assert.Equal([new TrackInfo("youtube", Zoo, "Me at the zoo", TimeSpan.FromSeconds(19))], tracks);
	}

	[Theory]
	[InlineData("--exec rm -rf /")]
	[InlineData("-x")]
	[InlineData("javascript:alert(1)")]
	[InlineData("/etc/passwd")]
	public async Task SearchTermThatLooksLikeAnOptionStaysPartOfTheSearch(string term)
	{
		runner.AnswerWith("search.json");

		await source.ResolveAsync(term, 1, TestContext.Current.CancellationToken);

		Assert.Equal(["--", $"ytsearch1:{term}"], runner.Request.Arguments.TakeLast(2));
	}

	[Fact]
	public async Task SearchWithoutResultFindsNothing()
	{
		runner.AnswerWith("search-empty.json");

		var (tracks, _) = await source.ResolveAsync("qzxjvkqwpz", 1, TestContext.Current.CancellationToken);

		Assert.Empty(tracks);
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	public async Task EmptySearchTermNeverReachesYtDlp(string term)
	{
		await Assert.ThrowsAsync<MediaException>(() => source.ResolveAsync(term, 1, TestContext.Current.CancellationToken));

		Assert.Empty(runner.Runs);
	}

	[Theory]
	[InlineData(Playlist)]
	[InlineData("https://music.youtube.com/playlist?list=OLAK5uy_example")]
	[InlineData("https://www.youtube.com/@jawed")]
	[InlineData("https://www.youtube.com/watch?list=PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI")]
	public async Task LinkThatIsNoVideoIsListedAsAPlaylistUpToTheLimitWithin120Seconds(string link)
	{
		runner.AnswerWith("playlist.json");

		await source.ResolveAsync(link, 5, TestContext.Current.CancellationToken);

		var (request, limits) = Assert.Single(runner.Runs);
		Assert.Equal(
			["--ignore-config", "--no-warnings", "--no-playlist", "--flat-playlist", "--playlist-end", "5", "--dump-single-json", "--", link],
			request.Arguments);
		Assert.Equal(TimeSpan.FromSeconds(120), limits?.Timeout);
	}

	[Theory]
	[InlineData("https://www.youtube.com/watch?v=fOT0BUpITw8&list=PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI")]
	[InlineData("https://youtu.be/fOT0BUpITw8?list=PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI")]
	[InlineData("https://www.youtube.com/shorts/fOT0BUpITw8")]
	public async Task LinkToAVideoInAPlaylistIsOneTrack(string link)
	{
		runner.AnswerWith("track.json");

		await source.ResolveAsync(link, 100, TestContext.Current.CancellationToken);

		Assert.Equal(
			["--ignore-config", "--no-warnings", "--no-playlist", "--format", "bestaudio/best", "--dump-single-json", "--", link],
			runner.Request.Arguments);
	}

	[Fact]
	public async Task PlaylistIsReadFromTheRecordedOutput()
	{
		runner.AnswerWith("playlist.json");

		var (tracks, _) = await source.ResolveAsync(Playlist, 100, TestContext.Current.CancellationToken);

		Assert.Equal(5, tracks.Count);
		Assert.Equal(
			new TrackInfo("youtube", "https://www.youtube.com/watch?v=fOT0BUpITw8", "BELLAKEO (Video Oficial) - Peso Pluma, Anitta",
				TimeSpan.FromSeconds(235)),
			tracks[0]);
		Assert.Equal(new TrackInfo("youtube", "https://www.youtube.com/watch?v=s6cdjJvGM2o", "La Diabla", TimeSpan.FromSeconds(173)), tracks[4]);
	}

	[Fact]
	public async Task PlaylistNeverGivesMoreThanTheLimit()
	{
		runner.AnswerWith("playlist.json");

		var (tracks, _) = await source.ResolveAsync(Playlist, 2, TestContext.Current.CancellationToken);

		Assert.Equal(["fOT0BUpITw8", "NFvDHYMzj9U"], tracks.Select(track => track.Link[^11..]));
	}

	[Fact]
	public async Task EntriesThatAreNoVideosOfYouTubeAreLeftOut()
	{
		runner.AnswerWith("""
			{"_type": "playlist", "entries": [
				{"url": "https://www.youtube.com/watch?v=jNQXAC9IVRw", "title": "Me at the zoo", "duration": 19},
				{"url": "https://example.com/watch?v=jNQXAC9IVRw", "title": "Elsewhere"},
				{"url": "https://www.youtube.com/@jawed/shorts", "title": "jawed - Shorts"},
				{"url": "https://www.youtube.com/watch?v=dQw4w9WgXcQ"},
				null
			]}
			""");

		var (tracks, _) = await source.ResolveAsync(Playlist, 100, TestContext.Current.CancellationToken);

		Assert.Equal([new TrackInfo("youtube", Zoo, "Me at the zoo", TimeSpan.FromSeconds(19))], tracks);
	}

	[Fact]
	public async Task MissingPlaylistIsAnError()
	{
		runner.AnswerWith("", exitCode: 1, recordedError: "playlist-missing.stderr.txt");

		var error = await Assert.ThrowsAsync<MediaException>(() => source.ResolveAsync(Playlist, 100, TestContext.Current.CancellationToken));

		Assert.StartsWith("Unable to download API page", error.Message);
	}

	[Fact]
	public async Task LinkThatStartsLikeAnOptionStaysAfterTheOptions()
	{
		runner.AnswerWith("track.json");
		const string link = "https://www.youtube.com/watch?v=-exec";

		await source.ResolveAsync(link, 1, TestContext.Current.CancellationToken);

		Assert.Equal(["--", link], runner.Request.Arguments.TakeLast(2));
	}

	[Fact]
	public async Task ErrorOfYtDlpIsReportedWithoutItsPrefix()
	{
		runner.AnswerWith("", exitCode: 1, recordedError: "unavailable.stderr.txt");

		var error = await Assert.ThrowsAsync<MediaException>(() => source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken));

		Assert.Equal(new MediaFailure(MediaProblem.Unavailable, "This video is unavailable"), MediaFailure.Of(error));
	}

	/// <summary>
	/// The bot stops when nothing can be played at all, but only skips a video that is private, for example. So it has to know
	/// which of the two it is. Without the advice for those who run yt-dlp by hand, which nobody in a chat can follow.
	/// </summary>
	[Theory]
	[InlineData(MediaProblem.Blocked, "Sign in to confirm you’re not a bot.",
		" Use --cookies-from-browser or --cookies for the authentication. See  https://github.com/yt-dlp/yt-dlp/wiki/FAQ  for how to")]
	[InlineData(MediaProblem.Blocked, "This content isn't available, try again later. The current session has been rate-limited by YouTube for up to an hour.",
		" It is recommended to use `-t sleep` to add a delay between video requests to avoid exceeding the rate limit.")]
	[InlineData(MediaProblem.Blocked, "Unable to download API page: HTTP Error 429: Too Many Requests", " (caused by <HTTPError 429: Too Many Requests>)")]
	[InlineData(MediaProblem.Blocked, "Unable to download webpage: HTTP Error 403: Forbidden", " (caused by <HTTPError 403: Forbidden>)")]
	[InlineData(MediaProblem.Unreachable, "Unable to download API page: HTTP Error 503: Service Unavailable", " (caused by <HTTPError 503: Service Unavailable>)")]
	[InlineData(MediaProblem.Unreachable, "Unable to download API page: ('Unable to connect to proxy', NewConnectionError(\"[Errno 111] Connection refused\"))",
		" (caused by ProxyError('(\\'Unable to connect to proxy\\', NewConnectionError(\"[Errno 111] Connection refused\"))'))")]
	[InlineData(MediaProblem.ToolFailed, "Requested format is not available.", " Use --list-formats for a list of available formats")]
	[InlineData(MediaProblem.ToolFailed, "Failed to extract any player response",
		"; please report this issue on  https://github.com/yt-dlp/yt-dlp/issues?q=  , filling out the appropriate issue template.")]
	[InlineData(MediaProblem.Unavailable, "Unable to download API page: HTTP Error 404: Not Found", " (caused by <HTTPError 404: Not Found>)")]
	[InlineData(MediaProblem.Unavailable, "Unable to download API page: HTTP Error 400: Bad Request", " (caused by <HTTPError 400: Bad Request>)")]
	[InlineData(MediaProblem.Unavailable, "YouTube said: The playlist does not exist.", "")]
	[InlineData(MediaProblem.Unavailable, "Private video. If the owner of this video has granted you access, please sign in.",
		" Use --cookies-from-browser or --cookies for the authentication.")]
	[InlineData(MediaProblem.Unavailable, "Sign in to confirm your age. This video may be inappropriate for some users.",
		" Use --cookies-from-browser or --cookies for the authentication.")]
	public async Task ErrorSaysWhetherOnlyThisVideoIsConcerned(MediaProblem problem, string words, string advice)
	{
		runner.AnswerWith("", exitCode: 1, recordedError: $"ERROR: [youtube] jNQXAC9IVRw: {words}{advice}");

		var error = await Assert.ThrowsAsync<MediaException>(() => source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken));

		Assert.Equal(new MediaFailure(problem, words), MediaFailure.Of(error));
		Assert.Equal(problem == MediaProblem.Unavailable, MediaFailure.Of(error).IsOfTheTrack);
	}

	[Fact]
	public async Task YtDlpIsGivenTheCheckedDenoAsItsJavaScriptRuntime()
	{
		runner.AnswerWith("track.json");
		var withDeno = new YoutubeSource(runner, new MediaTools("/opt/yt-dlp", "/opt/ffmpeg", "/opt/deno/deno"));

		await withDeno.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken);
		await withDeno.GetStreamAsync(new TrackInfo("youtube", Zoo, "Me at the zoo", null), TestContext.Current.CancellationToken);

		Assert.All(runner.Runs, run => Assert.Equal(["--js-runtimes", "deno:/opt/deno/deno"], run.Request.Arguments.Take(2)));
	}

	[Theory]
	[InlineData("too-old.stderr.txt")]
	[InlineData("unknown-js-runtimes-option.stderr.txt")]
	[InlineData("ERROR: [youtube] dQw4w9WgXcQ: nsig extraction failed: Some formats may be missing")]
	[InlineData("ERROR: [youtube] dQw4w9WgXcQ: Signature extraction failed: Some formats may be missing")]
	[InlineData("ERROR: Your yt-dlp version (2025.06.30) is older than 90 days!")]
	[InlineData("ERROR: [jsc] Challenge solver lib script version 0.1.0 is not supported (source: python package, supported version: 0.3.1)")]
	public async Task ErrorThatMeansYtDlpIsTooOldIsReported(string recordedError)
	{
		var tools = new MediaTools("/opt/yt-dlp", "/opt/ffmpeg");
		var reports = 0;
		tools.YtDlpTooOld += () => reports++;
		runner.AnswerWith("", exitCode: 1, recordedError: recordedError);

		var error = await Assert.ThrowsAsync<MediaException>(() =>
			new YoutubeSource(runner, tools).ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken));

		Assert.Equal(new MediaFailure(MediaProblem.ToolTooOld, "yt-dlp is too old for YouTube."), MediaFailure.Of(error));
		Assert.Equal(1, reports);
	}

	[Fact]
	public async Task CallThatSucceedsIsReported()
	{
		var tools = new MediaTools("/opt/yt-dlp", "/opt/ffmpeg");
		var reports = 0;
		tools.YtDlpWorked += () => reports++;
		runner.AnswerWith("track.json");

		await new YoutubeSource(runner, tools).ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken);

		Assert.Equal(1, reports);
	}

	[Theory]
	[InlineData("unavailable.stderr.txt")]
	// What yt-dlp adds to every error it did not expect, also to its own bugs.
	[InlineData("ERROR: [youtube] dQw4w9WgXcQ: Unable to extract initial player response; please report this issue on  "
		+ "https://github.com/yt-dlp/yt-dlp/issues?q= , filling out the appropriate issue template. "
		+ "Confirm you are on the latest version using  yt-dlp -U")]
	public async Task OtherErrorsAreNotTakenForAnOldYtDlp(string recordedError)
	{
		var tools = new MediaTools("/opt/yt-dlp", "/opt/ffmpeg");
		var reports = 0;
		tools.YtDlpTooOld += () => reports++;
		runner.AnswerWith("", exitCode: 1, recordedError: recordedError);

		await Assert.ThrowsAsync<MediaException>(() =>
			new YoutubeSource(runner, tools).ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken));

		Assert.Equal(0, reports);
	}

	[Theory]
	[InlineData("")]
	[InlineData("not json")]
	[InlineData("{}")]
	[InlineData("{\"title\": 5}")]
	public async Task OutputThatIsNoTrackIsAnError(string output)
	{
		runner.AnswerWith(output);

		await Assert.ThrowsAsync<MediaException>(() => source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task StreamIsAskedForAgainWithAnAudioFormat()
	{
		runner.AnswerWith("track.json");
		var track = new TrackInfo("youtube", Zoo, "Me at the zoo", TimeSpan.FromSeconds(19));

		var stream = await source.GetStreamAsync(track, TestContext.Current.CancellationToken);

		var (request, limits) = Assert.Single(runner.Runs);
		Assert.Equal(
			["--ignore-config", "--no-warnings", "--no-playlist", "--format", "bestaudio/best", "--dump-single-json", "--", Zoo],
			request.Arguments);
		Assert.Equal(TimeSpan.FromSeconds(30), limits?.Timeout);
		Assert.Equal("rr1---sn-example.googlevideo.com", stream.Url.Host);
		Assert.Contains("itag=251", stream.Url.Query);
	}

	/// <summary>As YouTube answered for these in December 2026.</summary>
	[Theory]
	[InlineData("""{"title": "N.Y. State of Mind", "track": "N.Y. State of Mind", "artists": ["Nas"], "channel": "Nas"}""", "Nas")]
	[InlineData("""{"title": "Misaligned Logic", "track": null, "artists": null, "channel": "Cignol - Topic"}""", "Cignol")]
	[InlineData("""{"title": "Live - Remastered", "track": "Live - Remastered", "artists": ["Nas", "AZ"]}""", "Nas, AZ")]
	[InlineData("""{"title": "Iron Maiden", "track": "Iron Maiden", "artists": ["Iron Maiden"]}""", "Iron Maiden")]
	// The title says it already.
	[InlineData("""{"title": "NAS - Represent (Official Video)", "track": "Represent", "artists": ["Nas"]}""", null)]
	[InlineData("""{"title": "Jay Z - 99 Problems", "track": "99 Problems", "artists": ["JAŸ-Z"]}""", null)]
	// Whoever uploaded it need not perform it.
	[InlineData("""{"title": "Dj Premier - Classic", "track": null, "artists": null, "channel": "GSweed"}""", null)]
	[InlineData("""{"title": "Me at the zoo", "artists": [null, " "], "channel": "jawed"}""", null)]
	[InlineData("""{"title": "Me at the zoo", "channel": " - Topic"}""", null)]
	public async Task StreamTellsTheArtistUnlessTheTitleDoes(string output, string? artist)
	{
		runner.AnswerWith(output[..^1] + """, "url": "https://example.com/audio"}""");

		var stream = await source.GetStreamAsync(new TrackInfo("youtube", Zoo, "Zoo", null), TestContext.Current.CancellationToken);

		Assert.Equal(artist, stream.Artist);

		var (tracks, _) = await source.ResolveAsync(Zoo, 1, TestContext.Current.CancellationToken);

		Assert.Equal(artist, Assert.Single(tracks).Artist);
	}

	[Theory]
	[InlineData("{\"title\": \"Zoo\", \"url\": \"file:///etc/passwd\"}")]
	[InlineData("{\"title\": \"Zoo\", \"url\": \"concat:https://a|https://b\"}")]
	[InlineData("{\"title\": \"Zoo\"}")]
	public async Task StreamThatIsNoWebAddressIsRefused(string output)
	{
		runner.AnswerWith(output);
		var track = new TrackInfo("youtube", Zoo, "Zoo", null);

		await Assert.ThrowsAsync<MediaException>(() => source.GetStreamAsync(track, TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task TrackOfAnotherHostIsNeverStreamed()
	{
		var track = new TrackInfo("youtube", "https://example.com/video", "Zoo", null);

		await Assert.ThrowsAsync<MediaException>(() => source.GetStreamAsync(track, TestContext.Current.CancellationToken));

		Assert.Empty(runner.Runs);
	}
}
