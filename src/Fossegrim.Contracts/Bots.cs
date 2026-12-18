using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>
/// Body of <c>POST /api/v1/bots</c>, and of <c>PUT /api/v1/bots/{id}/settings</c>, which replaces all settings except the
/// secrets: a password that is <c>null</c> or left out stays as it is, and an empty one is removed. A new server address
/// removes both passwords unless they are given again in the same request.
/// </summary>
/// <param name="Channel">
/// Path of channel names such as <c>Lobby/Music</c> (a slash in a name is written as <c>\/</c>), or <c>/5</c> for a channel ID.
/// <c>null</c> or empty for the default channel of the TeamSpeak server.
/// </param>
/// <param name="ConnectOnStart">
/// Whether the bot connects when the server starts, if it was connected when the server stopped. <c>null</c> or left out
/// keeps it as it is; a new bot does.
/// </param>
public sealed record BotSettingsRequest(
	string? ServerAddress,
	string? Nickname,
	string? Channel,
	string? ServerPassword,
	string? ChannelPassword,
	bool? ConnectOnStart = null);

/// <summary>One entry of <c>GET /api/v1/bots</c>.</summary>
public sealed record BotSummary(Guid Id, string Nickname, BotConnection Connection);

/// <summary>Answer of <c>GET /api/v1/bots/{id}/state</c>.</summary>
/// <param name="Version">
/// Grows with every change of the bot, including its settings, while the server runs. Events carry it as well.
/// </param>
/// <param name="Queue">What plays after the current item, in this order.</param>
/// <param name="Played">What played before the current item, the last one last.</param>
public sealed record BotState(Guid Id, long Version, string Nickname, BotConnection Connection, NowPlaying Player,
	IReadOnlyList<QueueItem> Queue, IReadOnlyList<QueueItem> Played);

/// <param name="Reason">Why the bot is in this state, when that is not obvious.</param>
/// <param name="ChannelProblem">
/// Why the bot is not in the channel of its settings, when it could not join it on connecting. It stays where the
/// server put it then, usually in the default channel. <c>null</c> when it joined the channel, or once someone moved it.
/// </param>
public sealed record BotConnection(ConnectionState State, string? Reason, string? ChannelProblem = null);

[JsonConverter(typeof(JsonStringEnumConverter<ConnectionState>))]
public enum ConnectionState
{
	/// <summary>The bot is not supposed to be connected.</summary>
	[JsonStringEnumMemberName("stopped")]
	Stopped,

	[JsonStringEnumMemberName("connecting")]
	Connecting,

	/// <summary>The bot is on the server.</summary>
	[JsonStringEnumMemberName("connected")]
	Connected,

	/// <summary>The connection failed or was lost, and the bot waits a little before it tries again.</summary>
	[JsonStringEnumMemberName("backoff")]
	Backoff,

	/// <summary>The connection failed or was lost in a way that trying again cannot fix. The bot waits for someone to connect it again.</summary>
	[JsonStringEnumMemberName("failed")]
	Failed,
}

/// <summary>Answer of <c>GET</c> and <c>PUT /api/v1/bots/{id}/settings</c>. Secrets cannot be read.</summary>
/// <param name="ConnectOnStart">Whether the bot connects when the server starts, if it was connected when the server stopped.</param>
public sealed record BotSettings(
	string ServerAddress,
	string Nickname,
	string? Channel,
	SecretState ServerPassword,
	SecretState ChannelPassword,
	SecretState Identity,
	bool ConnectOnStart = true);

[JsonConverter(typeof(JsonStringEnumConverter<SecretState>))]
public enum SecretState
{
	[JsonStringEnumMemberName("notSet")]
	NotSet,

	[JsonStringEnumMemberName("set")]
	Set,
}

/// <summary>Body of <c>PUT /api/v1/bots/{id}/identity</c>.</summary>
/// <param name="Identity">
/// An identity as the TeamSpeak client exports it (<c>123VKh2…</c>), or a key as TS3AudioBot stores it.
/// </param>
/// <param name="KeyOffset">The <c>offset</c> TS3AudioBot stores next to the key. Other identities contain it.</param>
public sealed record ImportIdentityRequest(string? Identity, ulong KeyOffset = 0);
