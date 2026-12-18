using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>Body of <c>POST /api/v1/bots/{id}/queue</c>.</summary>
/// <param name="Query">
/// A YouTube link (http or https) to a video or a playlist, or a search term, of which the first result is used.
/// A playlist adds its tracks up to the playlist limit of the server settings.
/// </param>
/// <param name="Placement">Where it goes; last when left out.</param>
public sealed record EnqueueRequest(string? Query, Placement Placement = Placement.Last);

[JsonConverter(typeof(JsonStringEnumConverter<Placement>))]
public enum Placement
{
	[JsonStringEnumMemberName("last")]
	Last,

	/// <summary>Right after the current item.</summary>
	[JsonStringEnumMemberName("next")]
	Next,

	/// <summary>Instead of the current item, as soon as it is found. The queue goes on afterwards.</summary>
	[JsonStringEnumMemberName("now")]
	Now,
}

/// <summary>Body of <c>PUT /api/v1/bots/{id}/player/repeat</c>.</summary>
public sealed record RepeatRequest([property: JsonRequired] RepeatMode Mode);

[JsonConverter(typeof(JsonStringEnumConverter<RepeatMode>))]
public enum RepeatMode
{
	[JsonStringEnumMemberName("off")]
	Off,

	/// <summary>The current item plays again and again, until someone goes on.</summary>
	[JsonStringEnumMemberName("one")]
	One,

	/// <summary>What has played goes to the end of the queue again.</summary>
	[JsonStringEnumMemberName("all")]
	All,
}

/// <summary>
/// Answer of <c>POST /api/v1/bots/{id}/queue</c>: the item is in the queue and being resolved. The <c>playlist</c> event tells
/// when it has its title, or when it was removed because nothing was found.
/// </summary>
public sealed record EnqueueResponse(Guid ItemId);

/// <summary>Something someone asked to play.</summary>
/// <param name="Link">The link or search term as it was given; for a track of a playlist, the link of the track.</param>
/// <param name="Title"><c>null</c> while resolving.</param>
/// <param name="Duration"><c>null</c> while resolving, and for live streams.</param>
/// <param name="RequestedBy">The name of the TeamSpeak user who asked for it, or of the web interface.</param>
public sealed record QueueItem(Guid Id, string Link, string? Title, TimeSpan? Duration, string RequestedBy, QueueItemState State);

[JsonConverter(typeof(JsonStringEnumConverter<QueueItemState>))]
public enum QueueItemState
{
	/// <summary>The link is being looked up; title and duration follow.</summary>
	[JsonStringEnumMemberName("resolving")]
	Resolving,

	[JsonStringEnumMemberName("ready")]
	Ready,
}

/// <summary>Body of <c>POST /api/v1/bots/{id}/player/skip</c>.</summary>
/// <param name="CurrentItemId">
/// The item the client saw playing. When another one plays by now, nothing is skipped and the answer is <c>409</c>, so that
/// two clients that skip at the same time skip one track. <c>null</c> when nothing played, which starts the queue.
/// </param>
public sealed record SkipRequest([property: JsonRequired] Guid? CurrentItemId);

/// <summary>Body of <c>PUT /api/v1/bots/{id}/queue/{itemId}/position</c>, which puts an item of the queue at another place.</summary>
/// <param name="Position">
/// From 0 for the item that plays next; a number beyond the end puts it last. The current item is not in the queue and
/// cannot be moved.
/// </param>
public sealed record MoveRequest([property: JsonRequired] int Position);

/// <summary>Body of <c>PUT /api/v1/bots/{id}/player/position</c>, which goes on at another position of the current item.</summary>
/// <param name="CurrentItemId">
/// The item the client saw playing. When another one plays by now, nothing changes and the answer is <c>409</c>.
/// </param>
/// <param name="Position">
/// From 0 to the duration of the item. An item whose duration is not known, such as a live stream, cannot be moved in.
/// What is paused stays paused and goes on from there.
/// </param>
public sealed record SeekRequest([property: JsonRequired] Guid CurrentItemId, [property: JsonRequired] TimeSpan Position);

/// <summary>Body of <c>PUT /api/v1/bots/{id}/player/volume</c>.</summary>
/// <param name="Volume">From 0 to 100.</param>
public sealed record VolumeRequest([property: JsonRequired] int Volume);

/// <summary>What the player of a bot is doing.</summary>
/// <param name="Current">The item that plays or is about to; <c>null</c> when idle.</param>
/// <param name="Volume">From 0 to 100; 50 until someone changes it. It stays across restarts of the server.</param>
/// <param name="Position">How far the current item got. The <c>position</c> event tells while it plays.</param>
public sealed record NowPlaying(PlayerState State, QueueItem? Current, int Volume, TimeSpan Position, RepeatMode Repeat);

[JsonConverter(typeof(JsonStringEnumConverter<PlayerState>))]
public enum PlayerState
{
	/// <summary>Nothing plays.</summary>
	[JsonStringEnumMemberName("idle")]
	Idle,

	/// <summary>The current item is being prepared.</summary>
	[JsonStringEnumMemberName("starting")]
	Starting,

	[JsonStringEnumMemberName("playing")]
	Playing,

	/// <summary>The current item waits where it was paused.</summary>
	[JsonStringEnumMemberName("paused")]
	Paused,
}
