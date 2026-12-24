// TS3AudioBot - An advanced Musicbot for Teamspeak 3
// Copyright (C) 2017  TS3AudioBot contributors
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the Open Software License v. 3.0
//
// You should have received a copy of the Open Software License along with this
// program. If not, see <https://opensource.org/licenses/OSL-3.0>.

using System.Globalization;
using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;

namespace Fossegrim.Media;

/// <summary>
/// Decodes a stream with ffmpeg into 48 kHz 16-bit stereo PCM. ffmpeg may only open web addresses, so that a stream
/// address can never make it read local files or use other protocols. Every track comes out equally loud: see
/// <see cref="TrackLoudness"/>.
/// </summary>
public sealed class FfmpegAudioSourceFactory(IProcessRunner runner, MediaTools tools, TimeProvider time) : IAudioSourceFactory
{
	/// <summary>How long ffmpeg may take to deliver the first audio.</summary>
	public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

	/// <summary>How long a read may wait for more audio before the stream counts as broken.</summary>
	public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

	/// <summary>How long ffmpeg may take to exit after it closed its output.</summary>
	internal static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(1);

	/// <summary>
	/// How long ffmpeg may take to measure a stream. A song takes a second or two, and a start may wait for it.
	/// </summary>
	internal static readonly ProcessLimits MeasureLimits = new(TimeSpan.FromSeconds(10), 1024, 64 * 1024);

	private const int MaxErrorBytes = 16 * 1024;
	private const int FirstReadSize = 3840;

	// YouTube answers 403 for the first seconds after yt-dlp handed out a stream address, so ffmpeg connects again on
	// HTTP errors. It waits 0, 1, 3 and 7 seconds between the tries, which ends well within StartTimeout.
	private static readonly string[] PreLinkConf =
	[
		"-hide_banner", "-nostats", "-nostdin", "-threads", "1", "-protocol_whitelist", "https,tls,tcp,http",
		"-reconnect", "1", "-reconnect_on_http_error", "4xx,5xx", "-reconnect_delay_max", "8",
	];
	private static readonly string[] PostLinkConf = ["-ac", "2", "-ar", "48000", "-f", "s16le", "-acodec", "pcm_s16le", "pipe:1"];

	// About the first ten minutes, which say enough about a longer track. YouTube slows down whoever asks for more at once.
	private static readonly string[] MeasuredPart = ["-end_offset", "10485760"];

	public async Task<StreamInfo> MeasureAsync(StreamInfo stream, CancellationToken cancellationToken)
	{
		CheckAddress(stream);
		try
		{
			// The result is in the log, at the level "info".
			var measured = await runner.RunAsync(new ProcessRequest(tools.Ffmpeg,
			[
				"-loglevel", "info", .. PreLinkConf, .. MeasuredPart, "-i", stream.Url.AbsoluteUri,
				"-vn", "-af", TrackLoudness.Meter, "-f", "null", "-",
			]), MeasureLimits, cancellationToken);
			return measured.ExitCode == 0 ? stream with { Loudness = TrackLoudness.Read(measured.Error) } : stream;
		}
		catch (MediaException)
		{
			// It took too long, or ffmpeg did not start. Playing it says what is wrong, if anything is.
			return stream;
		}
	}

	public async Task<IAudioSource> OpenAsync(StreamInfo stream, TimeSpan start, CancellationToken cancellationToken)
	{
		CheckAddress(stream);
		string[] seek = start > TimeSpan.Zero
			? ["-ss", string.Create(CultureInfo.InvariantCulture, $@"{(int)start.TotalHours:00}:{start:mm\:ss\.fff}")]
			: [];
		using var timeout = new CancellationTokenSource(StartTimeout, time);
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
		var process = runner.Start(new ProcessRequest(tools.Ffmpeg,
		[
			"-loglevel", "error", .. PreLinkConf, .. seek, "-i", stream.Url.AbsoluteUri,
			"-vn", "-af", TrackLoudness.FilterFor(stream.Loudness), .. PostLinkConf,
		]), MaxErrorBytes);
		try
		{
			// Waits here rather than on the audio thread, which would only send silence meanwhile.
			var first = new byte[FirstReadSize];
			var read = await process.Output.ReadAsync(first, cancellation.Token);
			if (read == 0)
				throw new MediaException(MediaProblem.NoAudio, await FailureAsync(process, "ffmpeg could not read the stream"));
			return new FfmpegAudioSource(process, first.AsMemory(0, read), time);
		}
		catch (OperationCanceledException) when (timeout.IsCancellationRequested)
		{
			process.Dispose();
			throw new MediaException(MediaProblem.NoAudio, $"ffmpeg delivered no audio within {StartTimeout.TotalSeconds:0} seconds.");
		}
		catch
		{
			process.Dispose();
			throw;
		}
	}

	private static void CheckAddress(StreamInfo stream)
	{
		if (stream.Url.Scheme != Uri.UriSchemeHttps && stream.Url.Scheme != Uri.UriSchemeHttp)
			throw new MediaException(MediaProblem.NoAudio, "The stream is not a web address.");
	}

	/// <summary>What ffmpeg said when it ended without audio.</summary>
	private async Task<string> FailureAsync(IRunningProcess process, string what)
	{
		var exited = await Task.WhenAny(process.Exited, Task.Delay(ExitTimeout, time)) == process.Exited;
		var error = process.Error.Trim();
		return exited && error.Length > 0 ? $"{what}: {error}" : $"{what}.";
	}
}

/// <summary>
/// The output of one ffmpeg process. Disposing it kills ffmpeg. A read that waits longer than
/// <see cref="FfmpegAudioSourceFactory.StallTimeout"/> kills it too, and the stream breaks off; time between reads, such as
/// a pause, does not count.
/// </summary>
internal sealed class FfmpegAudioSource : IAudioSource
{
	private readonly IRunningProcess process;
	private readonly TimeProvider time;
	private readonly ITimer stall;

	// What was read already while opening, and is handed out first.
	private ReadOnlyMemory<byte> pending;
	private bool ended;
	private volatile bool stalled;

	public FfmpegAudioSource(IRunningProcess process, ReadOnlyMemory<byte> first, TimeProvider time)
	{
		this.process = process;
		this.time = time;
		pending = first;
		stall = time.CreateTimer(_ => Stall(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
	}

	public int Read(Span<byte> pcm)
	{
		if (!pending.IsEmpty)
		{
			var count = Math.Min(pcm.Length, pending.Length);
			pending.Span[..count].CopyTo(pcm);
			pending = pending[count..];
			return count;
		}
		if (ended)
			return 0;

		int read;
		try
		{
			stall.Change(FfmpegAudioSourceFactory.StallTimeout, Timeout.InfiniteTimeSpan);
			read = process.Output.Read(pcm);
		}
		catch (Exception e) when (e is IOException or ObjectDisposedException)
		{
			read = 0;
		}
		finally
		{
			stall.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		}
		if (read > 0 && !stalled)
			return read;

		ended = true;
		if (stalled)
			throw new MediaException(
				MediaProblem.StreamBroke,
				$"The stream broke off: ffmpeg delivered no audio for {FfmpegAudioSourceFactory.StallTimeout.TotalSeconds:0} seconds.");
		// ffmpeg closes its output just before it exits.
		if (ExitCode() == 0)
			return 0;
		var error = process.Error.Trim();
		throw new MediaException(MediaProblem.StreamBroke, error.Length > 0 ? $"The stream broke off: {error}" : "The stream broke off.");
	}

	public void Dispose()
	{
		stall.Dispose();
		process.Dispose();
	}

	/// <summary>The exit code, or <c>null</c> when ffmpeg does not exit in time.</summary>
	private int? ExitCode()
	{
		try
		{
			return process.Exited.WaitAsync(FfmpegAudioSourceFactory.ExitTimeout, time).GetAwaiter().GetResult();
		}
		catch (TimeoutException)
		{
			return null;
		}
	}

	private void Stall()
	{
		stalled = true;
		process.Dispose();
	}
}
