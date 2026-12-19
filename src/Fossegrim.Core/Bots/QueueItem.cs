using System.Collections.Immutable;
using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>Something someone asked to play.</summary>
/// <param name="Link">
/// The link or search term as it was given, never a stream address; for a track of a playlist, the link of the track.
/// </param>
/// <param name="Track"><c>null</c> while the link is being resolved.</param>
public sealed record QueueItem(Guid Id, string Link, RequestedBy RequestedBy, TrackInfo? Track)
{
	public bool IsResolved => Track is not null;
}

/// <summary>Who asked for an item, as it is kept with the item.</summary>
/// <param name="Id">The <see cref="Requester.Id"/>.</param>
public sealed record RequestedBy(string Id, string Name);

/// <summary>What the player is doing.</summary>
/// <param name="Current">The item that plays or is about to; <c>null</c> when idle.</param>
/// <param name="Volume">From 0 to <see cref="MaxVolume"/>, as users choose it; the playback decides how loud that is.</param>
public sealed record PlayerView(PlayerState State, QueueItem? Current, int Volume)
{
	public const int MaxVolume = 100;
	public const int DefaultVolume = 50;

	/// <summary>How far the current item got, as far as it is known.</summary>
	public TimeSpan Position { get; init; }

	/// <summary>
	/// Who performs the current item, when that is known and its title does not say it; at the latest once its stream is there.
	/// </summary>
	public string? Artist { get; init; }

	/// <summary>What happens when an item ends.</summary>
	public RepeatMode Repeat { get; init; }

	/// <summary>Nothing plays; the volume stays.</summary>
	public PlayerView ToIdle() => this with { State = PlayerState.Idle, Current = null, Position = TimeSpan.Zero, Artist = null };
}

/// <summary>What plays and what follows, as anyone who listens may know it.</summary>
/// <param name="Queue">What plays after the current item, in this order.</param>
public sealed record PlaybackView(PlayerView Player, ImmutableList<QueueItem> Queue);

/// <summary>How the bot is doing, as anyone who listens may know it.</summary>
/// <param name="Ping">How long the voice server takes to answer; <c>null</c> when it is not known.</param>
public sealed record BotStatus(BotConnection Connection, TimeSpan? Ping, PlaybackView Playback);

/// <summary>Where something new goes.</summary>
public enum Placement
{
	/// <summary>Behind everything else.</summary>
	Last,

	/// <summary>Right after the current item.</summary>
	Next,

	/// <summary>Instead of the current item, as soon as it is found. The queue goes on afterwards.</summary>
	Now,
}

public enum RepeatMode
{
	/// <summary>Each item plays once.</summary>
	Off,

	/// <summary>The current item plays again and again, until someone goes on.</summary>
	One,

	/// <summary>What has played goes to the end of the queue again.</summary>
	All,
}

public enum PlayerState
{
	/// <summary>Nothing plays.</summary>
	Idle,

	/// <summary>The current item is being prepared: a fresh stream, the audio opened.</summary>
	Starting,

	/// <summary>The audio of the current item is being sent.</summary>
	Playing,

	/// <summary>The current item waits where it was paused.</summary>
	Paused,
}
