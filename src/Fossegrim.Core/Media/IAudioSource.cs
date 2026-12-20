namespace Fossegrim.Core.Media;

/// <summary>Port: opens the audio of a stream.</summary>
public interface IAudioSourceFactory
{
	/// <summary>
	/// Finds out how loud a stream is, so that its audio can be made as loud as that of every other. Takes a second or two.
	/// </summary>
	/// <returns>The stream with its <see cref="StreamInfo.Loudness"/>, or as it was when that could not be found out in time.</returns>
	/// <exception cref="MediaException">The stream can never be read.</exception>
	Task<StreamInfo> MeasureAsync(StreamInfo stream, CancellationToken cancellationToken);

	/// <summary>Completes once audio can be read. It is as loud as that of every other track.</summary>
	/// <param name="start">Where in the track to begin.</param>
	/// <exception cref="MediaException">The stream cannot be read.</exception>
	Task<IAudioSource> OpenAsync(StreamInfo stream, TimeSpan start, CancellationToken cancellationToken);
}

/// <summary>The audio of one track as 48 kHz 16-bit stereo PCM. Disposing it frees everything it holds, such as processes.</summary>
public interface IAudioSource : IDisposable
{
	/// <summary>Called by the audio pipeline only, never by the bot. May wait for the audio to arrive.</summary>
	/// <returns>The number of bytes read; 0 at the end of the track.</returns>
	/// <exception cref="MediaException">The stream broke off.</exception>
	int Read(Span<byte> pcm);
}
