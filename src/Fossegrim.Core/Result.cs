namespace Fossegrim.Core;

/// <summary>What a use case answers: a value, or the reason why nothing was done.</summary>
public abstract record Result<T>
{
	private Result() { }

	public sealed record Ok(T Value) : Result<T>;

	public sealed record Refused(Refusal Reason) : Result<T>;

	/// <summary>Continues with the value, if there is one.</summary>
	internal Result<TNext> Then<TNext>(Func<T, Result<TNext>> next) => this switch
	{
		Ok(var value) => next(value),
		Refused(var reason) => reason,
		_ => throw new InvalidOperationException(),
	};

	/// <inheritdoc cref="Then{TNext}(Func{T, Result{TNext}})"/>
	internal Task<Result<TNext>> Then<TNext>(Func<T, Task<Result<TNext>>> next) => this switch
	{
		Ok(var value) => next(value),
		Refused(var reason) => Task.FromResult<Result<TNext>>(reason),
		_ => throw new InvalidOperationException(),
	};

	public static implicit operator Result<T>(T value) => new Ok(value);

	public static implicit operator Result<T>(Refusal reason) => new Refused(reason);
}

public enum Refusal
{
	/// <summary>The role of the requester does not allow it.</summary>
	Forbidden,
	BotNotFound,

	/// <summary>The bot has too much to do to accept more.</summary>
	MailboxFull,

	/// <summary>The bot did not answer in time. It may still do what was asked.</summary>
	NoAnswer,
	InvalidServerAddress,
	InvalidNickname,
	InvalidChannel,
	InvalidPassword,
	InvalidIdentity,

	/// <summary>Only http and https links to the hosts of a media source can be played.</summary>
	LinkNotAllowed,

	/// <summary>The player is idle.</summary>
	NothingPlaying,

	/// <summary>There is nothing to play.</summary>
	QueueEmpty,

	/// <summary>The requester may only add at the end of the queue.</summary>
	MayOnlyAdd,

	/// <summary>Nothing played before that could be played again.</summary>
	NoPreviousTrack,

	/// <summary>The item is neither queued nor playing.</summary>
	ItemNotFound,

	/// <summary>The volume goes from 0 to <see cref="Bots.PlayerView.MaxVolume"/>.</summary>
	InvalidVolume,

	/// <summary>The item the requester saw playing is no longer the current one.</summary>
	NotCurrent,

	/// <summary>A playlist must be allowed to add 1 to <see cref="Settings.ServerSettings.MaxPlaylistLimit"/> tracks.</summary>
	InvalidPlaylistLimit,

	/// <summary>The path of a tool must be complete, see <see cref="Settings.ToolSettings.IsValid"/>.</summary>
	InvalidToolPath,

	/// <summary>A DJ group or user is empty, too long or has spaces, or there are too many of them.</summary>
	InvalidChatRoles,

	/// <summary>Only the web interface controls the bot; in chat, users may only ask what plays.</summary>
	ChatControlOff,

	/// <summary>Only users in the channel of the bot may do this.</summary>
	NotInChannel,

	/// <summary>A Listener may only skip or remove items the Listener asked for.</summary>
	NotOwnItem,

	/// <summary>The bot is not on its server.</summary>
	NotConnected,

	/// <summary>The bot cannot join the channel, for example for a missing permission.</summary>
	ChannelNotJoined,

	/// <summary>Nothing could be found, or the search failed.</summary>
	SearchFailed,

	/// <summary>
	/// A place in the queue counts from 0, and a position in a track goes from 0 to its end. A track whose length is not
	/// known, such as a live stream, has no position to go to.
	/// </summary>
	InvalidPosition,
}
