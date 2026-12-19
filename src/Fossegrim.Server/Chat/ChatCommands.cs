using System.Collections.Concurrent;
using System.Globalization;
using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;

namespace Fossegrim.Server.Chat;

/// <summary>
/// The chat commands of TeamSpeak users: turns each into the same use case as the web interface, and decides where the
/// answer goes. Answers that come later, such as what was added, the bot gives by itself. Anything that is not a known
/// command is ignored, because other bots may listen as well.
/// </summary>
internal sealed partial class ChatCommands(
	BotService bots, IServerSettingsStore settings, TimeProvider time, ILogger<ChatCommands> logger) : IHostedService
{
	private const int SearchResults = 5;
	private const int HistoryShown = 10;

	/// <summary>By how much <c>!volume up</c> and <c>!volume down</c> change it.</summary>
	private const int VolumeStep = 10;

	/// <summary>How long the numbers of a search can be chosen from.</summary>
	private static readonly TimeSpan ChoiceLifetime = TimeSpan.FromMinutes(10);

	/// <summary>Every name of a command with the one the texts know it by.</summary>
	private static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
	{
		["play"] = "play", ["p"] = "play",
		["add"] = "add", ["a"] = "add",
		["playnext"] = "playnext", ["addnext"] = "playnext", ["insert"] = "playnext",
		["search"] = "search", ["find"] = "search",
		["playlist"] = "playlist", ["list"] = "playlist", ["queue"] = "playlist", ["q"] = "playlist",
		["next"] = "next", ["skip"] = "next", ["n"] = "next", ["fwd"] = "next",
		["ffwd"] = "ffwd",
		["previous"] = "previous", ["prev"] = "previous", ["back"] = "previous",
		["jump"] = "jump", ["goto"] = "jump",
		["pause"] = "pause",
		["resume"] = "resume", ["unpause"] = "resume", ["continue"] = "resume",
		["stop"] = "stop",
		["np"] = "np", ["song"] = "np", ["playing"] = "np", ["nowplaying"] = "np",
		["this"] = "this", ["current"] = "this",
		["status"] = "status",
		["seek"] = "seek",
		["volume"] = "volume", ["vol"] = "volume", ["v"] = "volume",
		["repeat"] = "repeat", ["loop"] = "repeat",
		["remove"] = "remove", ["rm"] = "remove", ["delete"] = "remove",
		["move"] = "move", ["mv"] = "move",
		["shuffle"] = "shuffle", ["mix"] = "shuffle",
		["clear"] = "clear",
		["history"] = "history",
		["come"] = "come", ["join"] = "come",
		["home"] = "home", ["leave"] = "home",
		["help"] = "help", ["commands"] = "help",
	};

	/// <summary>What the last search of each TeamSpeak user found, to choose from.</summary>
	private readonly ConcurrentDictionary<(Guid Bot, string User), Choice> choices = new();

	/// <summary>The commands, by the names the texts know them by.</summary>
	internal static IEnumerable<string> All => Names.Values.Distinct();

	// When the server started, as a timestamp of the clock.
	private long startedAt;

	public Task StartAsync(CancellationToken cancellationToken)
	{
		startedAt = time.GetTimestamp();
		bots.ChatMessageReceived += OnMessage;
		return Task.CompletedTask;
	}

	public Task StopAsync(CancellationToken cancellationToken)
	{
		bots.ChatMessageReceived -= OnMessage;
		return Task.CompletedTask;
	}

	private void OnMessage(Guid bot, ChatMessage message)
	{
		if (Parse(message.Text) is not { Command: var typed, Argument: var argument }
			|| !Names.TryGetValue(typed, out var name)
			|| bots.ChatRequester(bot, message.Sender) is not Result<Requester>.Ok(var requester))
			return;
		_ = Run(bot, Handle(name, argument, new Command(bot, requester, ChatOrigin.Of(message), message.Sender)));
	}

	private Task<Reply?> Handle(string name, string argument, Command command) => name switch
	{
		"play" => argument.Length == 0 ? Resume(command) : Play(command, argument),
		"add" => Enqueue(command, name, argument, Placement.Last),
		"playnext" => Enqueue(command, name, argument, Placement.Next),
		"search" => Search(command, argument),
		"playlist" => Show(command, playback =>
			new Reply(command.Origin.Answer, new ChatNotice.Playlist(playback, Number(argument) ?? 1))),
		"next" => Next(command, Number(argument) ?? 1),
		"ffwd" => Next(command, 2),
		"previous" => Starts(command, bots.Previous(command.Bot, command.By), player => player.Current?.Track),
		"jump" => Number(argument) is { } number
			? Starts(command, bots.JumpAt(command.Bot, number, command.By), item => item.Track)
			: Misused(command, name),
		"pause" => Done(command, bots.Pause(command.Bot, command.By), new ChatNotice.Paused()),
		"resume" => Resume(command),
		"stop" => Done(command, bots.Stop(command.Bot, command.By), new ChatNotice.Stopped()),
		"np" => Show(command, playback => new Reply(command.Origin.Answer, new ChatNotice.Current(playback.Player))),
		"this" => Show(command, playback => new Reply(command.Origin.Answer, new ChatNotice.CurrentTrack(playback.Player))),
		"status" => Task.FromResult<Reply?>(bots.Status(command.Bot, command.By) switch
		{
			Result<BotStatus>.Ok(var status) => new Reply(command.Origin.Answer, new ChatNotice.Status(status, ServerVersion.Text,
				time.GetElapsedTime(startedAt), status.Connection.Since is { } since ? time.GetElapsedTime(since) : null)),
			Result<BotStatus>.Refused(var reason) => command.Refused(reason),
			_ => null,
		}),
		"seek" => Seek(command, argument),
		"volume" => Volume(command, argument),
		"repeat" => Repeat(command, argument),
		"remove" => Number(argument) is { } number
			? Done(command, bots.RemoveAt(command.Bot, number, command.By), removed => new ChatNotice.Removed(removed))
			: Misused(command, name, RequesterRole.Listener),
		"move" => Move(command, argument),
		"shuffle" => Done(command, bots.Shuffle(command.Bot, command.By), count => new ChatNotice.Shuffled(count)),
		"clear" => Done(command, bots.Clear(command.Bot, command.By), count => new ChatNotice.Cleared(count)),
		"history" => Task.FromResult<Reply?>(bots.History(command.Bot, command.By) switch
		{
			Result<IReadOnlyList<HistoryEntry>>.Ok(var all) =>
				new Reply(command.Origin.Private, new ChatNotice.History([.. all.Take(HistoryShown)])),
			Result<IReadOnlyList<HistoryEntry>>.Refused(var reason) => command.Refused(reason),
			_ => null,
		}),
		"come" => Moves(command, bots.Come(command.Bot, command.Sender, command.By),
			command.Sender.InChannelOfBot ? new ChatNotice.AlreadyHere() : null),
		"home" => Moves(command, bots.GoHome(command.Bot, command.By)),
		"help" => Names.TryGetValue(argument.TrimStart('!').ToLowerInvariant(), out var about)
			? Usage(command, about)
			: Task.FromResult<Reply?>(new Reply(command.Origin.Private, new ChatNotice.Help())),
		_ => Task.FromResult<Reply?>(null),
	};

	/// <summary>A number stands for what a search found before, or else for an item of the playlist.</summary>
	private Task<Reply?> Play(Command command, string query) =>
		Number(query) is { } number && Chosen(command, number) is null
			&& bots.Playback(command.Bot, command.By) is Result<PlaybackView>.Ok(var playback)
			&& number >= 1 && number <= playback.Queue.Count
			? Handle("jump", query, command)
			: Enqueue(command, "play", query, Placement.Now);

	/// <summary>The bot confirms the item itself once it is resolved.</summary>
	private async Task<Reply?> Enqueue(Command command, string name, string query, Placement placement)
	{
		if (query.Length == 0)
			return bots.MayEnqueue(command.Bot, command.By) is { } refusal ? command.Refused(refusal) : await Usage(command, name);
		if (Number(query) is { } number && Chosen(command, number) is { } chosen)
			query = chosen.Link;
		return await bots.Enqueue(command.Bot, query, placement, command.By, command.Origin) is Result<Guid>.Refused(var reason)
			? command.Refused(reason)
			: null;
	}

	private async Task<Reply?> Search(Command command, string term)
	{
		if (term.Length == 0 || MediaSources.IsLink(term))
			return await Usage(command, "search");
		switch (await bots.Search(command.Bot, term, SearchResults, command.By))
		{
		case Result<IReadOnlyList<TrackInfo>>.Ok(var found):
			foreach (var (user, old) in choices)
				if (time.GetElapsedTime(old.FoundAt) >= ChoiceLifetime)
					choices.TryRemove(user, out _);
			choices[(command.Bot, command.By.Id)] = new Choice(found, time.GetTimestamp());
			return new Reply(command.Origin.Private, new ChatNotice.Found(found));
		case Result<IReadOnlyList<TrackInfo>>.Refused(var reason):
			return command.Refused(reason);
		default:
			return null;
		}
	}

	/// <summary>The track with this number in what the user searched for last, if that is not long ago.</summary>
	private TrackInfo? Chosen(Command command, int number) =>
		choices.TryGetValue((command.Bot, command.By.Id), out var choice) && time.GetElapsedTime(choice.FoundAt) < ChoiceLifetime
			? choice.Tracks.ElementAtOrDefault(number - 1)
			: null;

	private async Task<Reply?> Resume(Command command)
	{
		if (bots.Playback(command.Bot, command.By) is not Result<PlaybackView>.Ok({ Player: var before }))
			return null;
		return before.State switch
		{
			PlayerState.Paused => await Done(command, bots.Play(command.Bot, command.By), new ChatNotice.Resumed()),
			PlayerState.Idle => await Starts(command, bots.Play(command.Bot, command.By), player => player.Current?.Track),
			_ => await Done(command, bots.Play(command.Bot, command.By), player => new ChatNotice.Current(player)),
		};
	}

	/// <param name="count">1 for the next track, 2 for the one after it.</param>
	private async Task<Reply?> Next(Command command, int count)
	{
		if (count < 1)
			return await Misused(command, "next", RequesterRole.Listener);
		return await bots.SkipCurrent(command.Bot, command.By, count) switch
		{
			Result<SkippedItems>.Ok({ Items: { Count: > 0 } skipped }) => new Reply(command.Origin.Answer, new ChatNotice.Skipped(skipped)),
			Result<SkippedItems>.Refused(var reason) => command.Refused(reason),
			_ => null,
		};
	}

	/// <summary><c>1:30</c> or <c>90</c> from the start; <c>+30</c> and <c>-10</c> from where it is.</summary>
	private Task<Reply?> Seek(Command command, string argument)
	{
		var sign = argument.StartsWith('-') ? -1 : 1;
		var relative = argument.StartsWith('+') || argument.StartsWith('-');
		return Time(relative ? argument[1..] : argument) is { } length
			? Done(command, bots.SeekCurrent(command.Bot, sign * length, !relative, command.By),
				player => new ChatNotice.WentTo(player.Position))
			: Misused(command, "seek");
	}

	/// <summary><c>40</c> sets it; <c>+10</c>, <c>-10</c>, <c>up</c> and <c>down</c> change it; alone it says what it is.</summary>
	private Task<Reply?> Volume(Command command, string argument)
	{
		if (argument.Length == 0)
			return Show(command, playback => new Reply(command.Origin.Answer, new ChatNotice.VolumeSet(playback.Player.Volume)));
		int? change = argument.ToLowerInvariant() switch
		{
			"up" => VolumeStep,
			"down" => -VolumeStep,
			['+', .. var louder] => Number(louder),
			['-', .. var quieter] => -Number(quieter),
			_ => null,
		};
		// What is no number is refused like any volume outside the range, once the requester may set it.
		return Done(command,
			change is { } by
				? bots.ChangeVolume(command.Bot, by, command.By)
				: bots.SetVolume(command.Bot, Number(argument.TrimEnd('%')) ?? -1, command.By),
			player => new ChatNotice.VolumeSet(player.Volume));
	}

	/// <summary>Alone it turns repeating everything on, or repeating off.</summary>
	private Task<Reply?> Repeat(Command command, string argument)
	{
		if (bots.Playback(command.Bot, command.By) is not Result<PlaybackView>.Ok({ Player.Repeat: var now }))
			return Task.FromResult<Reply?>(null);
		RepeatMode? mode = argument.ToLowerInvariant() switch
		{
			"" => now == RepeatMode.Off ? RepeatMode.All : RepeatMode.Off,
			"off" or "none" or "aus" => RepeatMode.Off,
			"one" or "track" or "song" or "single" or "eins" => RepeatMode.One,
			"all" or "playlist" or "queue" or "on" or "alle" => RepeatMode.All,
			_ => null,
		};
		return mode is { } wanted
			? Done(command, bots.SetRepeat(command.Bot, wanted, command.By), new ChatNotice.Repeating(wanted))
			: Misused(command, "repeat");
	}

	private Task<Reply?> Move(Command command, string argument) =>
		argument.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [var from, var to]
			&& Number(from) is { } number && Number(to) is { } target and >= 1
			? Done(command, bots.MoveAt(command.Bot, number, target, command.By), moved => new ChatNotice.Moved(moved, target))
			: Misused(command, "move");

	/// <summary>Explains a command that was used in a way that means nothing, unless the requester may not use it at all.</summary>
	private Task<Reply?> Misused(Command command, string name, RequesterRole minimum = RequesterRole.DJ) =>
		bots.MayControl(command.Bot, minimum, command.By) is { } refusal
			? Task.FromResult<Reply?>(command.Refused(refusal))
			: Usage(command, name);

	private static Task<Reply?> Usage(Command command, string name) =>
		Task.FromResult<Reply?>(new Reply(command.Origin.Private, new ChatNotice.Usage(name)));

	/// <summary>Answers from what plays and what follows.</summary>
	private Task<Reply?> Show(Command command, Func<PlaybackView, Reply> answer) =>
		Task.FromResult<Reply?>(bots.Playback(command.Bot, command.By) switch
		{
			Result<PlaybackView>.Ok(var playback) => answer(playback),
			Result<PlaybackView>.Refused(var reason) => command.Refused(reason),
			_ => null,
		});

	/// <summary>Confirms a command where it came from.</summary>
	private static Task<Reply?> Done<T>(Command command, Task<Result<T>> running, ChatNotice confirmation) =>
		Done(command, running, _ => confirmation);

	/// <inheritdoc cref="Done{T}(Command, Task{Result{T}}, ChatNotice)"/>
	private static async Task<Reply?> Done<T>(Command command, Task<Result<T>> running, Func<T, ChatNotice> confirmation) =>
		await running switch
		{
			Result<T>.Ok(var value) => new Reply(command.Origin.Answer, confirmation(value)),
			Result<T>.Refused(var reason) => command.Refused(reason),
			_ => null,
		};

	/// <summary>Confirms what starts now, unless the channel reads that anyway when it does.</summary>
	private async Task<Reply?> Starts<T>(Command command, Task<Result<T>> running, Func<T, TrackInfo?> starting) =>
		await running switch
		{
			Result<T>.Ok(var value) when starting(value) is { } track
				&& (command.Origin.Answer is not ChatTarget.Channel || !settings.Load().NowPlayingMessage) =>
				new Reply(command.Origin.Answer, new ChatNotice.PlaysNow(track)),
			Result<T>.Refused(var reason) => command.Refused(reason),
			_ => null,
		};

	/// <summary>Everyone sees the bot move, so only a refusal is told, and what is to be said when it does not move.</summary>
	private static async Task<Reply?> Moves(Command command, Task<Result<BotState>> running, ChatNotice? stays = null) =>
		await running is Result<BotState>.Refused(var reason) ? command.Refused(reason)
		: stays is not null ? new Reply(command.Origin.Answer, stays)
		: null;

	/// <summary>A whole number of digits only; <c>null</c> for anything else.</summary>
	private static int? Number(string text) =>
		int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

	/// <summary>Seconds, <c>m:ss</c> or <c>h:mm:ss</c>; <c>null</c> for anything else.</summary>
	private static TimeSpan? Time(string text)
	{
		var parts = text.Split(':').Select(Number).ToList();
		if (parts.Count > 3 || parts.Contains(null) || parts.Skip(1).Any(part => part >= 60))
			return null;
		return TimeSpan.FromSeconds(parts.Aggregate(0L, (seconds, part) => seconds * 60 + part!.Value));
	}

	/// <summary>The name of the command in lower case and the rest of the message.</summary>
	private static (string Command, string Argument)? Parse(string text)
	{
		var trimmed = text.Trim();
		if (!trimmed.StartsWith('!'))
			return null;
		var end = trimmed.IndexOfAny([' ', '\t', '\n', '\r']);
		return end < 0
			? (trimmed[1..].ToLowerInvariant(), "")
			: (trimmed[1..end].ToLowerInvariant(), trimmed[end..].Trim());
	}

	private async Task Run(Guid bot, Task<Reply?> handling)
	{
		try
		{
			if (await handling is var (target, notice))
				bots.Answer(bot, target, notice);
		}
		catch (Exception e)
		{
			LogFailed(e);
		}
	}

	[LoggerMessage(LogLevel.Error, "A chat command failed")]
	private partial void LogFailed(Exception exception);

	/// <summary>One chat command to one bot.</summary>
	private sealed record Command(Guid Bot, Requester By, ChatOrigin Origin, ChatSender Sender)
	{
		/// <summary>Refusals go to the requester alone.</summary>
		public Reply Refused(Refusal reason) => new(Origin.Private, new ChatNotice.Refused(reason));
	}

	private sealed record Reply(ChatTarget Target, ChatNotice Notice);

	private sealed record Choice(IReadOnlyList<TrackInfo> Tracks, long FoundAt);
}
