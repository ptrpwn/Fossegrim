using System.Collections.Immutable;

namespace Fossegrim.Core.Bots;

/// <summary>What everyone who may see the bot can see of it.</summary>
/// <param name="Version">Grows with every change of the bot, including its settings.</param>
/// <param name="Queue">What plays after the current item, in this order.</param>
/// <param name="Played">What played before the current item, the last one last, so that one can go back to it.</param>
public sealed record BotState(Guid Id, long Version, string Nickname, BotConnection Connection, PlayerView Player,
	ImmutableList<QueueItem> Queue, ImmutableList<QueueItem> Played)
{
	/// <summary>How many played items a bot keeps to go back to.</summary>
	public const int MaxPlayed = 100;
}

/// <param name="Reason">Why the bot is in this state, when that is not obvious.</param>
/// <param name="ChannelProblem">Why the bot is not in the channel of its settings, when it could not join it on connecting.</param>
public sealed record BotConnection(ConnectionState State, string? Reason = null, string? ChannelProblem = null)
{
	/// <summary>When the bot connected, as a timestamp of the clock; <c>null</c> while it is not connected.</summary>
	public long? Since { get; init; }
}

public enum ConnectionState
{
	/// <summary>The bot is not supposed to be connected.</summary>
	Stopped,
	Connecting,
	Connected,

	/// <summary>The bot waits a little before it tries to connect again.</summary>
	Backoff,

	/// <summary>The bot waits for someone to connect it again.</summary>
	Failed,
}
