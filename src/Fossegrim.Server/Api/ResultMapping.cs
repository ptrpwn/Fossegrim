using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Settings;

namespace Fossegrim.Server.Api;

internal static class ResultMapping
{
	public static IResult ToHttp<T>(this Result<T> result, Func<T, IResult> ok) => result switch
	{
		Result<T>.Ok(var value) => ok(value),
		Result<T>.Refused(var reason) => Problem(reason),
		_ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
	};

	private static IResult Problem(Refusal reason)
	{
		var (status, detail) = Describe(reason);
		return TypedResults.Problem(statusCode: status, detail: detail);
	}

	private static (int Status, string Detail) Describe(Refusal reason)
	{
		return reason switch
		{
			Refusal.Forbidden => (StatusCodes.Status403Forbidden,
				"This is not allowed."),
			Refusal.BotNotFound => (StatusCodes.Status404NotFound,
				"There is no such bot."),
			Refusal.MailboxFull => (StatusCodes.Status503ServiceUnavailable,
				"The bot is too busy. Try again later."),
			Refusal.NoAnswer => (StatusCodes.Status503ServiceUnavailable,
				"The bot did not answer in time. It may still do what was asked."),
			Refusal.InvalidServerAddress => (StatusCodes.Status400BadRequest,
				$"The server address must have 1 to {BotSettings.MaxServerAddressLength} characters and no spaces."),
			Refusal.InvalidNickname => (StatusCodes.Status400BadRequest,
				$"The nickname must have {BotSettings.MinNicknameLength} to {BotSettings.MaxNicknameLength} characters and no control characters."),
			Refusal.InvalidChannel => (StatusCodes.Status400BadRequest,
				$"The channel must have at most {BotSettings.MaxChannelLength} characters and no control characters."),
			Refusal.InvalidPassword => (StatusCodes.Status400BadRequest,
				$"A password must have at most {PasswordChanges.MaxLength} characters."),
			Refusal.InvalidIdentity => (StatusCodes.Status400BadRequest,
				"This is not a valid TeamSpeak identity."),
			Refusal.LinkNotAllowed => (StatusCodes.Status400BadRequest,
				"Only http and https links to YouTube can be played."),
			Refusal.NothingPlaying => (StatusCodes.Status409Conflict,
				"Nothing is playing."),
			Refusal.QueueEmpty => (StatusCodes.Status409Conflict,
				"The queue is empty."),
			Refusal.NoPreviousTrack => (StatusCodes.Status409Conflict,
				"Nothing played before."),
			Refusal.ChannelNotJoined => (StatusCodes.Status409Conflict,
				"The bot cannot join that channel."),
			Refusal.SearchFailed => (StatusCodes.Status404NotFound,
				"The search found nothing."),
			Refusal.ItemNotFound => (StatusCodes.Status404NotFound,
				"The item is neither queued nor playing."),
			Refusal.InvalidVolume => (StatusCodes.Status400BadRequest,
				$"The volume goes from 0 to {PlayerView.MaxVolume}."),
			Refusal.NotCurrent => (StatusCodes.Status409Conflict,
				"The item is no longer the current one. Nothing was done."),
			Refusal.InvalidPlaylistLimit => (StatusCodes.Status400BadRequest,
				$"The playlist limit must be 1 to {ServerSettings.MaxPlaylistLimit}."),
			Refusal.InvalidToolPath => (StatusCodes.Status400BadRequest,
				$"The path of a tool must be complete, from the root of the file system, and have at most {Core.Settings.ToolSettings.MaxPathLength} characters."),
			Refusal.InvalidChatRoles => (StatusCodes.Status400BadRequest,
				$"A DJ group or user must have 1 to {ChatRoles.MaxEntryLength} characters and no spaces, and there may be up to {ChatRoles.MaxEntries} of each."),
			Refusal.ChatControlOff or Refusal.NotInChannel or Refusal.NotOwnItem or Refusal.MayOnlyAdd => (StatusCodes.Status403Forbidden,
				"The chat roles of the bot do not allow this."),
			Refusal.NotConnected => (StatusCodes.Status409Conflict,
				"The bot is not connected."),
			Refusal.InvalidPosition => (StatusCodes.Status400BadRequest,
				"A place in the queue counts from 0, and a position in a track goes from 0 to its end. A track of unknown length has no position to go to."),
			_ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
		};
	}
}
