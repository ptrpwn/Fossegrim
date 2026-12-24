namespace Fossegrim.Core.Bots;

/// <summary>A change of a bot. Carries the full new state of its part and the state version the change led to.</summary>
public abstract record BotEvent
{
	private BotEvent() { }

	public abstract Guid BotId { get; }

	/// <summary>The <see cref="BotState.Version"/> right after the change.</summary>
	public abstract long Version { get; }

	/// <summary>The connection state or the nickname changed. Carries the whole state, but only these parts are new.</summary>
	public sealed record StateChanged(BotState State) : BotEvent
	{
		public override Guid BotId => State.Id;

		public override long Version => State.Version;
	}

	/// <summary>The playlist changed: items were added, removed, moved or resolved, or one of them started or ended.</summary>
	/// <param name="Queue">What plays next, in this order.</param>
	/// <param name="Played">What played before, the last one last.</param>
	public sealed record PlaylistChanged(
		Guid BotId, long Version, IReadOnlyList<QueueItem> Queue, IReadOnlyList<QueueItem> Played) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>The player changed its state or its current item.</summary>
	public sealed record NowPlayingChanged(Guid BotId, long Version, PlayerView Player) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>The current item played on; nothing else of the player changed. Sent at most about once per second.</summary>
	public sealed record PositionChanged(Guid BotId, long Version, Guid Item, TimeSpan Position) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>An item was skipped because it could not be played.</summary>
	/// <param name="Failure">Says why, without secrets.</param>
	public sealed record TrackSkipped(Guid BotId, long Version, QueueItem Item, Media.MediaFailure Failure) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>
	/// The player stopped by itself, because one track after the other could not be played. They are all in the queue again.
	/// </summary>
	/// <param name="Failure">Says why the last one could not be played, without secrets.</param>
	public sealed record PlaybackStopped(Guid BotId, long Version, Media.MediaFailure Failure) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>Nothing could be played for an item, so it was removed from the queue.</summary>
	/// <param name="Failure">Says why, without secrets.</param>
	public sealed record NotResolved(Guid BotId, long Version, QueueItem Item, Media.MediaFailure Failure) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>The bot was deleted. Nothing more is published about it.</summary>
	/// <param name="Version">After the version of its last change, so that whoever waits for a change hears of it.</param>
	public sealed record Deleted(Guid BotId, long Version) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}

	/// <summary>The settings changed.</summary>
	public sealed record SettingsChanged(Guid BotId, long Version, BotConfigurationView Configuration) : BotEvent
	{
		public override Guid BotId { get; } = BotId;

		public override long Version { get; } = Version;
	}
}
