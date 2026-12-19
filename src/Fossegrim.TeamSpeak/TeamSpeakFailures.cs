using Fossegrim.Core.Bots;
using TSLib;
using TSLib.Messages;

namespace Fossegrim.TeamSpeak;

/// <summary>What the errors of TeamSpeak servers mean for a bot, and how to tell it.</summary>
internal static class TeamSpeakFailures
{
	/// <summary>Who made the bot leave the server, and what they said.</summary>
	public sealed record Departure(string? Invoker, string? Message);

	/// <summary>The server refused the connection.</summary>
	public static ConnectionEvent.Lost Refused(CommandError error) => error switch
	{
		{ Id: TsErrorCode.server_invalid_password } =>
			new(ConnectionFailure.WrongServerPassword, "The server password is wrong."),
		// A flood ban looks like a ban; only its message tells them apart. It ends by itself.
		{ Id: TsErrorCode.connect_failed_banned or TsErrorCode.ban_flooding } when IsFloodBan(error) =>
			new(ConnectionFailure.Transient, "The server refuses the bot for a while because it connected too often."),
		{ Id: TsErrorCode.connect_failed_banned } =>
			new(ConnectionFailure.Banned, $"The bot is banned from the server{Details(error.ExtraMessage)}."),
		// The server tells the level it needs.
		{ Id: TsErrorCode.client_could_not_validate_identity } => new(ConnectionFailure.SecurityLevelTooLow,
			int.TryParse(error.ExtraMessage, out var level)
				? $"The server needs an identity of security level {level}."
				: "The security level of the identity is too low for the server."),
		_ => new(ConnectionFailure.Transient, TextOf(error)),
	};

	/// <summary>The connection ended, or the server refused it.</summary>
	/// <param name="departure">What the server said about the bot leaving, if anything.</param>
	public static ConnectionEvent.Lost Ended(DisconnectEventArgs e, Departure? departure) => e switch
	{
		{ Error: { } error } => Refused(error),
		{ ExitReason: Reason.KickedFromServer } => new(ConnectionFailure.KickedFromServer, Expelled("kicked", departure)),
		{ ExitReason: Reason.Banned } => new(ConnectionFailure.Banned, Expelled("banned", departure)),
		{ ExitReason: Reason.Timeout } => new(ConnectionFailure.Transient, "The server does not answer."),
		{ ExitReason: Reason.SocketError } => new(ConnectionFailure.Transient, "The server cannot be reached."),
		{ ExitReason: Reason.ServerStopped or Reason.ServerShutdown } =>
			new(ConnectionFailure.Transient, "The server was stopped."),
		_ => new(ConnectionFailure.Transient, "The server closed the connection."),
	};

	/// <summary>What the server said, with the permission the bot lacks when the server named one.</summary>
	public static string TextOf(CommandError error)
	{
		var text = string.IsNullOrEmpty(error.ExtraMessage) ? error.Message : $"{error.Message} ({error.ExtraMessage})";
		return error.MissingPermissionId is { } permission and not (TsPermission.undefined or TsPermission.unknown)
			? $"{text} ({Lacking(permission.ToString())})"
			: text;
	}

	/// <summary>The names say what they are: b_ is for yes or no, i_ for a number that has to be high enough.</summary>
	private static string Lacking(string permission) =>
		permission.StartsWith("i_", StringComparison.Ordinal) ? $"{permission} is too low" : $"{permission} is missing";

	private static bool IsFloodBan(CommandError error) =>
		error.Id == TsErrorCode.ban_flooding
		|| (error.ExtraMessage?.StartsWith("flood prevention", StringComparison.OrdinalIgnoreCase) ?? false);

	private static string Expelled(string how, Departure? departure)
	{
		var by = string.IsNullOrEmpty(departure?.Invoker) ? $"The bot was {how}" : $"{departure.Invoker} {how} the bot";
		return string.IsNullOrEmpty(departure?.Message) ? $"{by} from the server." : $"{by} from the server: {departure.Message}";
	}

	private static string Details(string? extra) =>
		string.IsNullOrWhiteSpace(extra) ? "" : $" ({extra.ReplaceLineEndings(" ").Trim()})";
}
