using System.Collections.Immutable;
using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>
/// What the bot does about tracks that cannot be played. One of them is skipped. Several in a row, for reasons that are not
/// theirs, mean that nothing can be played right now: then the bot stops, and the whole playlist stays.
/// </summary>
internal sealed partial class Bot
{
	/// <summary>After so many failures in a row, it is not the tracks.</summary>
	private const int MaxFailures = 3;

	/// <summary>
	/// A stream that was read for so long shows that tracks can be played. If it breaks off later, that is a new failure.
	/// </summary>
	private static readonly TimeSpan PlaysWell = TimeSpan.FromMinutes(1);

	// What could not be played since something last was, in its order. It is out of the queue, but not lost: it is stored with
	// it, and comes back when the bot stops because of it.
	private ImmutableList<BrokenItem> broken = [];

	// Whether the channel was told that a track could not be played, and nothing was played since. Of a whole playlist that
	// cannot be played, the first one says enough.
	private bool toldOfFailure;

	// The items that were being resolved when the player was stopped. They start nothing once they are.
	private HashSet<Guid> resolvingAtStop = [];

	/// <summary>Skips an item that cannot be played, or stops if that is no use.</summary>
	private void SkipBroken(QueueItem item, MediaFailure failure)
	{
		errors.PlaybackFailed(Id, item.Link, failure.Detail);
		broken = broken.Add(new BrokenItem(item, failure, state.Player.Position));
		if (broken.Count(other => !other.Failure.IsOfTheTrack) >= MaxFailures || (state.Queue.IsEmpty && MayPlayLater))
		{
			GiveUp(state.Queue, state.Played);
			return;
		}
		// Everyone heard a track break off, and nothing else will ever be said of one that is private, for example. With any
		// other reason the bot may be about to stop, which says it all.
		if (failure.IsOfTheTrack || failure.Problem == MediaProblem.StreamBroke)
			TellOfFailure(broken[^1]);
		events.Publish(new BotEvent.TrackSkipped(Id, state.Version, item, failure));
		// It does not count as played, so nobody goes back to it.
		Advance(state.Queue, state.Played);
	}

	/// <summary>
	/// Whether what could not be played is worth another try. Not a few tracks that are gone for good; but so many of them
	/// in a row may well be a mistake, whatever the media source says.
	/// </summary>
	private bool MayPlayLater => broken.Count >= MaxFailures || broken.Any(item => !item.Failure.IsOfTheTrack);

	/// <summary>Stops the player and says why. What could not be played is in the queue again, where it was.</summary>
	private void GiveUp(ImmutableList<QueueItem> queue, ImmutableList<QueueItem> played)
	{
		var first = broken[0];
		var failure = (broken.FindLast(item => !item.Failure.IsOfTheTrack) ?? broken[^1]).Failure;
		queue = queue.InsertRange(0, broken.Select(item => item.Item));
		ForgetFailures();
		GoIdle(queue, played);
		HoldQueue();
		// Of a long mix, nobody wants to search for the place.
		brokeOffAt = first.Position >= PlaysWell ? (first.Item.Id, first.Position) : null;
		Tell(ChatTarget.Channel.Instance, new ChatNotice.PlaybackStopped(failure));
		events.Publish(new BotEvent.PlaybackStopped(Id, state.Version, failure));
	}

	/// <summary>Tells the channel why an item was skipped, unless it was told so of one before.</summary>
	private void TellOfFailure(BrokenItem skipped)
	{
		if (toldOfFailure || skipped.Item.Track is not { } track)
			return;
		toldOfFailure = true;
		Tell(ChatTarget.Channel.Instance, new ChatNotice.TrackFailed(track, skipped.Failure));
	}

	/// <summary>
	/// Something was played, so what could not be is out for good. While everything repeats, it gets another try at the end,
	/// unless it is to blame itself.
	/// </summary>
	private void OnPlaysWell()
	{
		retried = false;
		if (state.Player.Repeat == RepeatMode.All)
			Change(state with { Queue = WithBroken(state.Queue, state.Queue.Count) });
		ForgetFailures();
	}

	private void ForgetFailures()
	{
		broken = [];
		toldOfFailure = false;
	}

	/// <summary>The queue with what may be played later at this index.</summary>
	private ImmutableList<QueueItem> WithBroken(ImmutableList<QueueItem> queue, int index)
	{
		var items = broken.Where(item => !item.Failure.IsOfTheTrack).Select(item => item.Item).ToList();
		return items.Count == 0 ? queue : queue.InsertRange(index, items);
	}

	/// <summary>Nothing starts by itself any more, until someone plays or adds something.</summary>
	private void HoldQueue()
	{
		held = true;
		resolvingAtStop = [.. state.Queue.Where(item => !item.IsResolved).Select(item => item.Id)];
	}

	/// <summary>An item that could not be played.</summary>
	/// <param name="Position">How far it had got.</param>
	private sealed record BrokenItem(QueueItem Item, MediaFailure Failure, TimeSpan Position);
}
