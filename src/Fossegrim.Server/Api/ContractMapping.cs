using Contracts = Fossegrim.Contracts;
using Core = Fossegrim.Core;
using Media = Fossegrim.Media;

namespace Fossegrim.Server.Api;

internal static class ContractMapping
{
	public static Contracts.YtDlpSettings ToContract(this Core.Settings.ToolSettings tools) => new(
		tools.YtDlp switch
		{
			Core.Settings.YtDlpSource.Managed => Contracts.YtDlpSource.Managed,
			Core.Settings.YtDlpSource.System => Contracts.YtDlpSource.System,
			_ => throw new ArgumentOutOfRangeException(nameof(tools), tools.YtDlp, null),
		},
		tools.YtDlpPath, tools.YtDlpUpdates, tools.DenoPath);

	public static Core.Settings.ToolSettings ToCore(this Contracts.YtDlpSettings tools) => new(
		tools.Source switch
		{
			Contracts.YtDlpSource.Managed => Core.Settings.YtDlpSource.Managed,
			Contracts.YtDlpSource.System => Core.Settings.YtDlpSource.System,
			_ => throw new ArgumentOutOfRangeException(nameof(tools), tools.Source, null),
		},
		tools.Path, tools.Updates, tools.DenoPath);

	public static Contracts.ToolsStatus ToContract(this Media.Tools.ToolsStatus status) =>
		new(status.YtDlp.ToContract(), status.Ffmpeg.ToContract(), status.Deno.ToContract());

	private static Contracts.ToolStatus ToContract(this Media.Tools.ToolStatus status) => new(status.State switch
	{
		Media.Tools.ToolState.Checking => Contracts.ToolState.Checking,
		Media.Tools.ToolState.Found => Contracts.ToolState.Found,
		Media.Tools.ToolState.Missing => Contracts.ToolState.Missing,
		Media.Tools.ToolState.TooOld => Contracts.ToolState.TooOld,
		_ => throw new ArgumentOutOfRangeException(nameof(status), status.State, null),
	}, status.Version);

	/// <summary>A notification that something could not be played, which says why in English and as a reason.</summary>
	/// <param name="track">The track it is about; <c>null</c> for all of them.</param>
	public static Contracts.Notification ToNotification(this Core.Media.MediaFailure failure, Contracts.NotificationKind kind,
		Guid bot, string? track, string text) => new(kind, text, bot)
	{
		Track = track,
		Reason = failure.Problem.ToContract(),
		SourceSays = failure.Problem is Core.Media.MediaProblem.Unavailable or Core.Media.MediaProblem.Blocked ? failure.Detail : null,
	};

	public static Contracts.PlaybackProblem ToContract(this Core.Media.MediaProblem problem) => problem switch
	{
		Core.Media.MediaProblem.NothingFound => Contracts.PlaybackProblem.NothingFound,
		Core.Media.MediaProblem.Unavailable => Contracts.PlaybackProblem.Unavailable,
		Core.Media.MediaProblem.NotPlayable => Contracts.PlaybackProblem.NotPlayable,
		Core.Media.MediaProblem.Blocked => Contracts.PlaybackProblem.Blocked,
		Core.Media.MediaProblem.Unreachable => Contracts.PlaybackProblem.Unreachable,
		Core.Media.MediaProblem.ToolTooOld => Contracts.PlaybackProblem.ToolTooOld,
		Core.Media.MediaProblem.ToolFailed => Contracts.PlaybackProblem.ToolFailed,
		Core.Media.MediaProblem.NoAudio => Contracts.PlaybackProblem.NoAudio,
		Core.Media.MediaProblem.StreamBroke => Contracts.PlaybackProblem.StreamBroke,
		_ => Contracts.PlaybackProblem.Unexpected,
	};

	public static Contracts.Language ToContract(this Core.Settings.Language language) => language switch
	{
		Core.Settings.Language.English => Contracts.Language.English,
		Core.Settings.Language.German => Contracts.Language.German,
		_ => throw new ArgumentOutOfRangeException(nameof(language), language, null),
	};

	public static Core.Settings.Language ToCore(this Contracts.Language language) => language switch
	{
		Contracts.Language.English => Core.Settings.Language.English,
		Contracts.Language.German => Core.Settings.Language.German,
		_ => throw new ArgumentOutOfRangeException(nameof(language), language, null),
	};

	public static Contracts.ServerLogLevel ToContract(this Core.Settings.ServerLogLevel level) => level switch
	{
		Core.Settings.ServerLogLevel.Trace => Contracts.ServerLogLevel.Trace,
		Core.Settings.ServerLogLevel.Debug => Contracts.ServerLogLevel.Debug,
		Core.Settings.ServerLogLevel.Information => Contracts.ServerLogLevel.Information,
		Core.Settings.ServerLogLevel.Warning => Contracts.ServerLogLevel.Warning,
		Core.Settings.ServerLogLevel.Error => Contracts.ServerLogLevel.Error,
		Core.Settings.ServerLogLevel.Critical => Contracts.ServerLogLevel.Critical,
		_ => throw new ArgumentOutOfRangeException(nameof(level), level, null),
	};

	public static Core.Settings.ServerLogLevel ToCore(this Contracts.ServerLogLevel level) => level switch
	{
		Contracts.ServerLogLevel.Trace => Core.Settings.ServerLogLevel.Trace,
		Contracts.ServerLogLevel.Debug => Core.Settings.ServerLogLevel.Debug,
		Contracts.ServerLogLevel.Information => Core.Settings.ServerLogLevel.Information,
		Contracts.ServerLogLevel.Warning => Core.Settings.ServerLogLevel.Warning,
		Contracts.ServerLogLevel.Error => Core.Settings.ServerLogLevel.Error,
		Contracts.ServerLogLevel.Critical => Core.Settings.ServerLogLevel.Critical,
		_ => throw new ArgumentOutOfRangeException(nameof(level), level, null),
	};

	public static Contracts.BotSummary ToSummary(this Core.Bots.BotState state) =>
		new(state.Id, state.Nickname, state.Connection.ToContract());

	public static Contracts.BotState ToContract(this Core.Bots.BotState state) =>
		new(state.Id, state.Version, state.Nickname, state.Connection.ToContract(), state.Player.ToContract(),
			state.Queue.ToContract(), state.Played.ToContract());

	public static IReadOnlyList<Contracts.QueueItem> ToContract(this IReadOnlyList<Core.Bots.QueueItem> queue) =>
		queue.Select(ToContract).ToList();

	public static Contracts.NowPlaying ToContract(this Core.Bots.PlayerView player) =>
		new(player.State.ToContract(), player.Current?.ToContract(), player.Volume, player.Position, player.Repeat.ToContract());

	public static Contracts.HistoryEntry ToContract(this Core.Bots.HistoryEntry entry) =>
		new(entry.Title, entry.Link, entry.RequestedBy, entry.PlayedAt);

	public static Contracts.QueueItem ToContract(this Core.Bots.QueueItem item) => new(
		item.Id,
		item.Link,
		item.Track?.Title,
		item.Track?.Duration,
		item.RequestedBy.Name,
		item.IsResolved ? Contracts.QueueItemState.Ready : Contracts.QueueItemState.Resolving);

	private static Contracts.RepeatMode ToContract(this Core.Bots.RepeatMode mode) => mode switch
	{
		Core.Bots.RepeatMode.Off => Contracts.RepeatMode.Off,
		Core.Bots.RepeatMode.One => Contracts.RepeatMode.One,
		Core.Bots.RepeatMode.All => Contracts.RepeatMode.All,
		_ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
	};

	/// <summary>.NET's converter for enums also takes numbers that stand for no mode; they count as the first one.</summary>
	public static Core.Bots.RepeatMode ToCore(this Contracts.RepeatMode mode) => mode switch
	{
		Contracts.RepeatMode.One => Core.Bots.RepeatMode.One,
		Contracts.RepeatMode.All => Core.Bots.RepeatMode.All,
		_ => Core.Bots.RepeatMode.Off,
	};

	/// <inheritdoc cref="ToCore(Contracts.RepeatMode)"/>
	public static Core.Bots.Placement ToCore(this Contracts.Placement placement) => placement switch
	{
		Contracts.Placement.Next => Core.Bots.Placement.Next,
		Contracts.Placement.Now => Core.Bots.Placement.Now,
		_ => Core.Bots.Placement.Last,
	};

	private static Contracts.PlayerState ToContract(this Core.Bots.PlayerState state) => state switch
	{
		Core.Bots.PlayerState.Idle => Contracts.PlayerState.Idle,
		Core.Bots.PlayerState.Starting => Contracts.PlayerState.Starting,
		Core.Bots.PlayerState.Playing => Contracts.PlayerState.Playing,
		Core.Bots.PlayerState.Paused => Contracts.PlayerState.Paused,
		_ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
	};

	public static Contracts.BotStateChanged ToEvent(this Core.Bots.BotState state) =>
		new(state.Id, state.Version, state.Nickname, state.Connection.ToContract());

	public static Contracts.BotSettings ToContract(this Core.Bots.BotConfigurationView configuration) => new(
		configuration.Settings.ServerAddress,
		configuration.Settings.Nickname,
		configuration.Settings.Channel,
		SecretState(configuration.HasServerPassword),
		SecretState(configuration.HasChannelPassword),
		SecretState(configuration.HasIdentity),
		configuration.Settings.ConnectOnStart);

	public static Contracts.ChatRoles ToContract(this Core.Bots.ChatRoles roles) => new(
		roles.Mode switch
		{
			Core.Bots.ChatControl.Everyone => Contracts.ChatControlMode.Everyone,
			Core.Bots.ChatControl.Selected => Contracts.ChatControlMode.Selected,
			Core.Bots.ChatControl.Nobody => Contracts.ChatControlMode.Nobody,
			_ => throw new ArgumentOutOfRangeException(nameof(roles), roles.Mode, null),
		},
		roles.DjGroups, roles.DjUsers, roles.ChannelOnly, roles.ListenersMayPlay);

	public static Core.Bots.ChatRoles ToCore(this Contracts.ChatRoles roles) => new(
		roles.Mode switch
		{
			Contracts.ChatControlMode.Everyone => Core.Bots.ChatControl.Everyone,
			Contracts.ChatControlMode.Selected => Core.Bots.ChatControl.Selected,
			Contracts.ChatControlMode.Nobody => Core.Bots.ChatControl.Nobody,
			_ => throw new ArgumentOutOfRangeException(nameof(roles), roles.Mode, null),
		},
		roles.DjGroups ?? [], roles.DjUsers ?? [], roles.ChannelOnly, roles.ListenersMayPlay);

	private static Contracts.SecretState SecretState(bool isSet) =>
		isSet ? Contracts.SecretState.Set : Contracts.SecretState.NotSet;

	private static Contracts.BotConnection ToContract(this Core.Bots.BotConnection connection) =>
		new(connection.State.ToContract(), connection.Reason, connection.ChannelProblem);

	private static Contracts.ConnectionState ToContract(this Core.Bots.ConnectionState state) => state switch
	{
		Core.Bots.ConnectionState.Stopped => Contracts.ConnectionState.Stopped,
		Core.Bots.ConnectionState.Connecting => Contracts.ConnectionState.Connecting,
		Core.Bots.ConnectionState.Connected => Contracts.ConnectionState.Connected,
		Core.Bots.ConnectionState.Backoff => Contracts.ConnectionState.Backoff,
		Core.Bots.ConnectionState.Failed => Contracts.ConnectionState.Failed,
		_ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
	};
}
