using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;

namespace Fossegrim.Core.Bots;

/// <summary>What the bot tells users in chat. The words come from <see cref="IChatTexts"/>.</summary>
public abstract record ChatNotice
{
	private ChatNotice() { }

	/// <summary>What a search found was added.</summary>
	/// <param name="Position">1 for the item that plays next.</param>
	public sealed record Added(TrackInfo Track, int Position) : ChatNotice;

	/// <summary>The tracks of a playlist were added.</summary>
	/// <param name="Limit">How many tracks a playlist adds at most.</param>
	public sealed record PlaylistAdded(int Count, int Limit) : ChatNotice;

	/// <summary>What a search found starts right away, as asked.</summary>
	public sealed record PlaysNow(TrackInfo Track) : ChatNotice;

	/// <param name="RequestedBy">The name of whoever asked for it.</param>
	public sealed record NowPlaying(TrackInfo Track, string RequestedBy) : ChatNotice;

	/// <summary>A request was not done.</summary>
	public sealed record Refused(Refusal Reason) : ChatNotice;

	/// <summary>Nothing could be found for a link or search that was accepted at first.</summary>
	public sealed record NotFound(string Link, MediaFailure Failure) : ChatNotice;

	/// <summary>A track was skipped because it could not be played. The channel reads it of the first one of several in a row.</summary>
	public sealed record TrackFailed(TrackInfo Track, MediaFailure Failure) : ChatNotice;

	/// <summary>The player stopped by itself, because one track after the other could not be played. The playlist stays.</summary>
	public sealed record PlaybackStopped(MediaFailure Failure) : ChatNotice;

	/// <summary>What plays now, or that nothing does.</summary>
	public sealed record Current(PlayerView Player) : ChatNotice;

	/// <summary>What plays now in short, to pass on: artist, title and link; or that nothing does.</summary>
	public sealed record CurrentTrack(PlayerView Player) : ChatNotice;

	/// <summary>How the bot is doing.</summary>
	/// <param name="Version">Of the server.</param>
	/// <param name="Running">How long the server has been running.</param>
	/// <param name="Connected">How long the bot has been on the voice server; <c>null</c> when it is not.</param>
	public sealed record Status(BotStatus Bot, string Version, TimeSpan Running, TimeSpan? Connected) : ChatNotice;

	/// <summary>What plays, and one page of what plays next.</summary>
	/// <param name="Page">From 1.</param>
	public sealed record Playlist(PlaybackView View, int Page) : ChatNotice
	{
		/// <summary>How many items one page shows.</summary>
		public const int PageSize = 10;
	}

	/// <summary>The tracks that were played last.</summary>
	/// <param name="Last">The last one first.</param>
	public sealed record History(IReadOnlyList<HistoryEntry> Last) : ChatNotice;

	/// <summary>What a search found, to choose from by number.</summary>
	public sealed record Found(IReadOnlyList<TrackInfo> Tracks) : ChatNotice;

	/// <summary>The chat commands in short.</summary>
	public sealed record Help : ChatNotice;

	/// <summary>How one command is used: for <c>!help</c> with its name, or when it was used in a way that means nothing.</summary>
	/// <param name="Command">One of the names the texts know.</param>
	public sealed record Usage(string Command) : ChatNotice;

	/// <summary>What repeating was switched to by a command that did not say it.</summary>
	public sealed record Repeating(RepeatMode Mode) : ChatNotice;

	/// <summary>The bot was asked to come, but is in the channel of the requester already.</summary>
	public sealed record AlreadyHere : ChatNotice;

	/// <summary>How loud it is.</summary>
	public sealed record VolumeSet(int Volume) : ChatNotice;
}

/// <summary>Port: the words of the chat notices.</summary>
public interface IChatTexts
{
	string Format(ChatNotice notice, Language language);
}

/// <summary>Where the bot answers a request that came in by chat, now or later.</summary>
/// <param name="Answer">Where the request came from: private chat or the channel.</param>
/// <param name="Private">The requester alone, for errors.</param>
public sealed record ChatOrigin(ChatTarget Answer, ChatTarget Private)
{
	public static ChatOrigin Of(ChatMessage message) => new(message.Origin, message.Sender.Private);
}
