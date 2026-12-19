using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>What a bot handles one after the other.</summary>
internal abstract record BotMessage
{
	/// <summary>A caller that waits for an answer.</summary>
	public abstract record Command<T> : BotMessage
	{
		public TaskCompletionSource<T> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public override void Fail(Exception exception) => Reply.TrySetException(exception);
	}

	public sealed record Connect : Command<BotState>;

	public sealed record Disconnect : Command<BotState>;

	public sealed record Configure(Func<BotConfiguration, BotConfiguration> Change) : Command<BotConfiguration>;

	/// <summary>The changed configuration is stored.</summary>
	public sealed record Configured(BotConfiguration Configuration, Configure Command) : BotMessage;

	/// <summary>The attempt to connect was successful.</summary>
	public sealed record Connected(ConnectionAttempt Attempt, string? ChannelProblem) : BotMessage;

	/// <summary>Something happened to the connection that nobody asked for, or it could not be established.</summary>
	public sealed record ConnectionChanged(ConnectionAttempt Attempt, ConnectionEvent Change) : BotMessage;

	/// <summary>It is time for the next attempt to connect.</summary>
	public sealed record RetryDue(ConnectionAttempt Attempt) : BotMessage;

	/// <param name="Origin">Where to answer in chat; <c>null</c> for a request that did not come by chat.</param>
	public sealed record Enqueue(string Query, Placement Placement, Requester By, ChatOrigin? Origin) : Command<Result<Guid>>;

	/// <summary>Resume what is paused, play again what was stopped, or start the queue.</summary>
	public sealed record Play : Command<Result<PlayerView>>;

	public sealed record Pause : Command<Result<PlayerView>>;

	/// <summary>Play nothing more and keep the queue.</summary>
	public sealed record Stop : Command<Result<PlayerView>>;

	/// <summary>Go back to the item that played before. The current one plays after it again.</summary>
	public sealed record Previous : Command<Result<PlayerView>>;

	/// <summary>Play an item of the queue now. The others stay where they are.</summary>
	public sealed record Jump(Guid Item) : Command<Result<QueueItem>>;

	/// <summary>Put the queue into a random order. Answers how many items it has.</summary>
	public sealed record Shuffle : Command<Result<int>>;

	/// <summary>Empty the queue; the current item plays on. Answers how many items were removed.</summary>
	public sealed record Clear : Command<Result<int>>;

	public sealed record SetRepeat(RepeatMode Mode) : Command<Result<PlayerView>>;

	/// <summary>Take an item out of the queue; the current item is skipped.</summary>
	/// <param name="OnlyOf">The requester whose items alone may be removed; <c>null</c> for anyone's.</param>
	public sealed record Remove(Guid Item, string? OnlyOf) : Command<Result<QueueItem>>;

	public sealed record SetVolume(int Volume) : Command<Result<PlayerView>>;

	/// <summary>Put an item of the queue at another place.</summary>
	/// <param name="Position">From 0 for the item that plays next; beyond the end for the last place.</param>
	public sealed record Move(Guid Item, int Position) : Command<Result<QueueItem>>;

	/// <summary>Go on at another position of the current item.</summary>
	/// <param name="Current">The item the caller saw playing. Nothing changes when another one plays by now.</param>
	public sealed record Seek(Guid Current, TimeSpan Position) : Command<Result<PlayerView>>;

	/// <param name="Current">
	/// The item the caller saw playing; <c>null</c> for none, which starts the queue. Nothing is skipped when something else
	/// plays by now.
	/// </param>
	/// <param name="OnlyOf">The requester whose items alone may be skipped; <c>null</c> for anyone's.</param>
	/// <param name="Count">How many items to go on by: 1 for the next one, 2 for the one after it.</param>
	public sealed record Skip(Guid? Current, string? OnlyOf, int Count) : Command<Result<PlayerView>>;

	/// <summary>Write in chat, after what the bot is writing already.</summary>
	public sealed record Answer(ChatTarget Target, ChatNotice Notice) : BotMessage;

	/// <summary>The media source found what an item stands for: one track, or the tracks of a playlist.</summary>
	/// <param name="Limit">How many tracks the media source was allowed to find.</param>
	/// <param name="Since">When the media source was asked, as a timestamp of the clock.</param>
	public sealed record Resolved(Guid Item, Resolution Found, int Limit, long Since) : BotMessage;

	/// <summary>The media source found nothing for an item.</summary>
	public sealed record NotResolved(Guid Item, MediaFailure Failure) : BotMessage;

	/// <summary>The audio of an item that is starting can be read.</summary>
	/// <param name="Stream">The stream it is read from, for a jump to another position of the item.</param>
	public sealed record StreamOpened(TrackStart Start, IAudioSource Source, ItemStream Stream) : BotMessage;

	/// <summary>An item that is starting cannot be played.</summary>
	public sealed record StreamFailed(TrackStart Start, MediaFailure Failure) : BotMessage;

	/// <summary>Something happened to what plays.</summary>
	public sealed record PlaybackChanged(PlaybackEvent Change) : BotMessage;

	/// <summary>The message could not be handled.</summary>
	public virtual void Fail(Exception exception) { }
}
