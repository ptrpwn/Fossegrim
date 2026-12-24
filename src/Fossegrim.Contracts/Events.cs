using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>
/// The names of the events that <c>GET /api/v1/events</c> sends as server-sent events, each with one of the records below
/// as JSON. The first event is a <see cref="Snapshot"/>; from then on each event carries the full state of its part and the
/// state version of its bot. The version grows with every change while the server runs; a client ignores what is older than
/// what it has. After a break the client connects again and gets a new snapshot.
/// </summary>
public static class EventNames
{
	/// <summary>A list of <see cref="BotState"/>: all bots as they are now.</summary>
	public const string Snapshot = "snapshot";

	/// <summary><see cref="BotStateChanged"/></summary>
	public const string Bot = "bot";

	/// <summary><see cref="PlaylistChanged"/></summary>
	public const string Playlist = "playlist";

	/// <summary><see cref="NowPlayingChanged"/></summary>
	public const string Player = "player";

	/// <summary><see cref="PlayerPositionChanged"/>, at most about once per second while an item plays.</summary>
	public const string Position = "position";

	/// <summary><see cref="BotSettingsChanged"/></summary>
	public const string Settings = "settings";

	/// <summary><see cref="BotDeleted"/>, after the last other events of the bot.</summary>
	public const string Deleted = "deleted";

	/// <summary><see cref="Contracts.Notification"/>: a short message to show.</summary>
	public const string Notification = "notification";

	/// <summary>Says nothing, so that nothing on the way takes the connection for dead.</summary>
	public const string KeepAlive = "ping";
}

/// <summary>The connection state of a bot.</summary>
public sealed record BotStateChanged(Guid BotId, long Version, string Nickname, BotConnection Connection);

/// <summary>The whole playlist of a bot, after items were added, resolved, moved or removed, or one of them started or ended.</summary>
public sealed record PlaylistChanged(
	Guid BotId, long Version, IReadOnlyList<QueueItem> Queue, IReadOnlyList<QueueItem> Played);

/// <summary>The player of a bot changed its state or its current item.</summary>
public sealed record NowPlayingChanged(Guid BotId, long Version, NowPlaying Player);

/// <summary>The current item of a bot played on; nothing else of its player changed.</summary>
/// <param name="ItemId">The current item.</param>
public sealed record PlayerPositionChanged(Guid BotId, long Version, Guid ItemId, TimeSpan Position);

/// <summary>A bot that is gone for good. It is no state, so it has no version.</summary>
public sealed record BotDeleted(Guid BotId);

/// <summary>
/// The settings of a bot as <c>GET /api/v1/bots/{id}/settings</c> shows them, without secrets, and its chat roles as
/// <c>GET /api/v1/bots/{id}/roles</c> shows them. Sent when either changes.
/// </summary>
public sealed record BotSettingsChanged(Guid BotId, long Version, BotSettings Settings, ChatRoles Roles);

/// <summary>Something to show for a moment. It is no state, so it has no version.</summary>
/// <param name="Text">The message in English.</param>
/// <param name="BotId">The bot it is about; <c>null</c> for the whole server.</param>
public sealed record Notification(NotificationKind Kind, string Text, Guid? BotId)
{
	/// <summary>
	/// Of <see cref="NotificationKind.TrackSkipped"/>: the title of the track. Of <see cref="NotificationKind.NotFound"/>:
	/// the link or search term. <c>null</c> for other kinds.
	/// </summary>
	public string? Track { get; init; }

	/// <summary>
	/// Why the track was skipped or removed; of <see cref="NotificationKind.PlaybackStopped"/>, why the last one could not be
	/// played. <c>null</c> for other kinds.
	/// </summary>
	public PlaybackProblem? Reason { get; init; }

	/// <summary>
	/// What the source said, in its own words, usually English; only of <see cref="PlaybackProblem.Unavailable"/> and
	/// <see cref="PlaybackProblem.Blocked"/>.
	/// </summary>
	public string? SourceSays { get; init; }
}

/// <summary>Why a track could not be found or played.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlaybackProblem>))]
public enum PlaybackProblem
{
	/// <summary>A search or a link found nothing.</summary>
	[JsonStringEnumMemberName("nothingFound")]
	NothingFound,

	/// <summary>The source refused the track and said why, in <see cref="Notification.SourceSays"/>.</summary>
	[JsonStringEnumMemberName("unavailable")]
	Unavailable,

	/// <summary>The link or the source of a track can no longer be played.</summary>
	[JsonStringEnumMemberName("notPlayable")]
	NotPlayable,

	/// <summary>The source turns the whole server away for now, and said how, in <see cref="Notification.SourceSays"/>.</summary>
	[JsonStringEnumMemberName("blocked")]
	Blocked,

	/// <summary>The source did not answer.</summary>
	[JsonStringEnumMemberName("unreachable")]
	Unreachable,

	/// <summary>yt-dlp on the server is too old for YouTube.</summary>
	[JsonStringEnumMemberName("toolTooOld")]
	ToolTooOld,

	/// <summary>yt-dlp or ffmpeg did not start, did not answer in time, or gave no usable answer.</summary>
	[JsonStringEnumMemberName("toolFailed")]
	ToolFailed,

	/// <summary>No audio could be read from the stream.</summary>
	[JsonStringEnumMemberName("noAudio")]
	NoAudio,

	/// <summary>The stream broke off while it played.</summary>
	[JsonStringEnumMemberName("streamBroke")]
	StreamBroke,

	/// <summary>Anything else.</summary>
	[JsonStringEnumMemberName("unexpected")]
	Unexpected,
}

[JsonConverter(typeof(JsonStringEnumConverter<NotificationKind>))]
public enum NotificationKind
{
	/// <summary>yt-dlp failed in a way that means it is too old for YouTube. <c>GET /api/v1/status</c> shows it as well.</summary>
	[JsonStringEnumMemberName("ytDlpTooOld")]
	YtDlpTooOld,

	/// <summary>A track of the bot could not be played and was skipped.</summary>
	[JsonStringEnumMemberName("trackSkipped")]
	TrackSkipped,

	/// <summary>
	/// The bot stopped, because one track after the other could not be played. They are all in the queue again.
	/// </summary>
	[JsonStringEnumMemberName("playbackStopped")]
	PlaybackStopped,

	/// <summary>
	/// Nothing could be played for a link or search term, so it was removed from the queue.
	/// </summary>
	[JsonStringEnumMemberName("notFound")]
	NotFound,
}
