using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>
/// Where the audio of an item can be read and how loud it is, got before it is needed: for the item that plays next, while
/// the current one plays, or kept of the items that played last for a jump to another position and for going back. A start
/// that has one does not wait for the media source, which takes seconds. Such an address expires, so it is used only for a
/// while.
/// </summary>
/// <param name="stream">Completes with <c>null</c> when the address could not be got or was given up; never fails.</param>
/// <param name="since">When getting it began, as a timestamp of the clock.</param>
internal sealed class ItemStream(Guid item, Task<StreamInfo?> stream, long since, CancellationTokenSource? cancellation = null)
{
	/// <summary>How long an address is used after it was got. Those of YouTube last a few hours.</summary>
	public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

	public Guid Item => item;

	public Task<StreamInfo?> Stream => stream;

	/// <summary>When getting it began, as a timestamp of the clock.</summary>
	public long Since => since;

	/// <summary>An address that is known already.</summary>
	public static ItemStream Known(Guid item, StreamInfo stream, long since) => new(item, Task.FromResult<StreamInfo?>(stream), since);

	/// <summary>Whether it is about the item and still young enough to be used.</summary>
	public bool Fits(Guid item, TimeProvider time) => item == Item && time.GetElapsedTime(since) < Lifetime;

	/// <summary>Stops getting it, such as yt-dlp that still runs for it. Does not wait for that.</summary>
	public void Cancel()
	{
		if (cancellation is not null)
			_ = cancellation.CancelAsync();
	}
}
