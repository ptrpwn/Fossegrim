using System.Collections.Immutable;
using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>
/// The player of the bot: which item plays and whether it plays. Every change of its state starts here, from a command or
/// from an event of the playback, the media or the connection.
/// </summary>
internal sealed partial class Bot
{
	/// <summary>"At most about once per second", with room for the playback to report a little early.</summary>
	private static readonly TimeSpan PositionInterval = TimeSpan.FromMilliseconds(900);

	/// <summary>
	/// How often the position of an item that plays is stored, at most. After a crash of the whole server it goes on at
	/// most this much earlier; a server that stops on its own stores where it is.
	/// </summary>
	private static readonly TimeSpan StoredPositionStep = TimeSpan.FromSeconds(5);

	// What was given to the playback last; null when nothing plays.
	private IAudioSource? playing;

	// Where in its track the source that plays began.
	private TimeSpan playingFrom;

	// The start of the current item that is under way; null when none is.
	private TrackStart? starting;

	// The streams of the items that played last, the last one last: for a jump to another position, and for going back.
	private readonly List<ItemStream> usedStreams = [];

	private const int MaxUsedStreams = 20;

	/// <summary>
	/// Whoever jumps into the last moment of a track wants its end. The duration is rounded, so there may be no audio left.
	/// </summary>
	private static readonly TimeSpan LastMoment = TimeSpan.FromSeconds(1);

	/// <summary>If there is no audio so close to the end of a track, it has ended: some have less audio than picture.</summary>
	private static readonly TimeSpan SilentEnd = TimeSpan.FromSeconds(10);

	// The stream of the item that plays next, got while the current one plays, so that it starts at once; null when none
	// is being got.
	private ItemStream? nextStream;

	// Whether the current item was started again after its stream broke off. If that does not play well, it is not tried a
	// third time.
	private bool retried;

	// An item that broke off when the bot stopped by itself, and how far it had got. It goes on there when it plays next.
	private (Guid Item, TimeSpan Position)? brokeOffAt;

	// Whether the channel was told that the current item plays. Not again when it goes on after a break.
	private bool announced;

	// When the position was published last, as a timestamp of the clock.
	private long? positionPublishedAt;

	// Whether the current item goes on where it is paused once the bot is connected: it was paused because the connection
	// was lost, or someone resumed it while the bot was not connected.
	private bool resumeOnConnect;

	// The last played tracks, newest first. Written by the loop only; everyone may read the current list.
	private volatile ImmutableList<HistoryEntry> history;

	// The last played track that was given to be stored. The next one waits for it.
	private Task storingHistory = Task.CompletedTask;

	// Whether the player was stopped, by someone or because nothing could be played. Then nothing starts by itself until
	// someone plays or adds something.
	private bool held;

	// The item that played when someone stopped the player, which plays again when someone plays. Null once something started.
	private Guid? stopped;

	/// <summary>The last played tracks, newest first.</summary>
	public IReadOnlyList<HistoryEntry> History => history;

	public async Task<Result<PlayerView>> Play() => (await Ask(new BotMessage.Play())).Then(player => player);

	public async Task<Result<PlayerView>> Pause() => (await Ask(new BotMessage.Pause())).Then(player => player);

	public async Task<Result<PlayerView>> StopPlayer() => (await Ask(new BotMessage.Stop())).Then(player => player);

	/// <param name="onlyOf">The requester whose items alone may be removed; <c>null</c> for anyone's.</param>
	public async Task<Result<QueueItem>> Remove(Guid item, string? onlyOf) =>
		(await Ask(new BotMessage.Remove(item, onlyOf))).Then(removed => removed);

	public async Task<Result<PlayerView>> SetVolume(int volume) =>
		(await Ask(new BotMessage.SetVolume(volume))).Then(player => player);

	/// <param name="position">From 0 for the item that plays next; beyond the end for the last place.</param>
	public async Task<Result<QueueItem>> Move(Guid item, int position) =>
		(await Ask(new BotMessage.Move(item, position))).Then(moved => moved);

	/// <param name="current">The item the caller saw playing. Nothing changes when another one plays by now.</param>
	public async Task<Result<PlayerView>> Seek(Guid current, TimeSpan position) =>
		(await Ask(new BotMessage.Seek(current, position))).Then(player => player);

	/// <param name="current">The item the caller saw playing; <c>null</c> for none, which starts the queue.</param>
	/// <param name="onlyOf">The requester whose items alone may be skipped; <c>null</c> for anyone's.</param>
	/// <param name="count">How many items to go on by: 1 for the next one, 2 for the one after it.</param>
	public async Task<Result<PlayerView>> Skip(Guid? current, string? onlyOf, int count = 1) =>
		(await Ask(new BotMessage.Skip(current, onlyOf, count))).Then(player => player);

	public async Task<Result<PlayerView>> Previous() => (await Ask(new BotMessage.Previous())).Then(player => player);

	public async Task<Result<QueueItem>> Jump(Guid item) => (await Ask(new BotMessage.Jump(item))).Then(jumped => jumped);

	public async Task<Result<int>> Shuffle() => (await Ask(new BotMessage.Shuffle())).Then(count => count);

	public async Task<Result<int>> Clear() => (await Ask(new BotMessage.Clear())).Then(count => count);

	public async Task<Result<PlayerView>> SetRepeat(RepeatMode mode) =>
		(await Ask(new BotMessage.SetRepeat(mode))).Then(player => player);

	/// <summary>Resumes what is paused, plays again what was stopped, or starts the queue.</summary>
	private Result<PlayerView> HandlePlay()
	{
		held = false;
		switch (state.Player.State)
		{
		case PlayerState.Paused when playing is not null:
			Audio.Paused = false;
			Change(state with { Player = state.Player with { State = PlayerState.Playing } });
			break;

		case PlayerState.Paused when state.Connection.State == ConnectionState.Connected:
			// Its source is gone; it goes on where it was paused.
			GoOn(state.Player.Current!, state.Player.Position, KnownStreamOf(state.Player.Current!));
			break;

		case PlayerState.Paused:
			resumeOnConnect = true;
			break;

		case PlayerState.Idle when stopped is { } last && state.Played.LastOrDefault()?.Id == last:
			return HandlePrevious();

		case PlayerState.Idle when state.Queue.IsEmpty:
			return Refusal.QueueEmpty;

		case PlayerState.Idle:
			PlayNext();
			break;
		}
		return state.Player;
	}

	private Result<PlayerView> HandlePause()
	{
		if (state.Player.State == PlayerState.Idle)
			return Refusal.NothingPlaying;
		resumeOnConnect = false;
		Hold();
		return state.Player;
	}

	private Result<PlayerView> HandleStop()
	{
		playNow.Clear();
		var current = state.Player.Current;
		var (queue, played) = WithoutCurrent(state.Queue);
		// Nobody was told yet of what may be played later, and it would be lost.
		queue = WithBroken(queue, 0);
		ForgetFailures();
		if (current is not null)
		{
			GoIdle(queue, played);
			stopped = current.Id;
		}
		else
			Change(state with { Queue = queue });
		HoldQueue();
		return state.Player;
	}

	private Result<PlayerView> HandlePrevious()
	{
		if (state.Played.LastOrDefault() is not { } previous)
			return Refusal.NoPreviousTrack;
		held = false;
		// While everything repeats, it waits at the end of the queue as well.
		var queue = state.Queue.RemoveAll(item => item.Id == previous.Id);
		if (state.Player.Current is { } current)
			queue = queue.Insert(0, current);
		Advance(queue.Insert(0, previous), state.Played.RemoveAt(state.Played.Count - 1));
		return state.Player;
	}

	private Result<QueueItem> HandleJump(Guid id)
	{
		if (state.Queue.Find(item => item.Id == id) is not { } wanted)
			return Refusal.ItemNotFound;
		held = false;
		if (wanted.IsResolved)
		{
			var (queue, played) = WithoutCurrent(state.Queue.Remove(wanted));
			Advance(queue.Insert(0, wanted), played);
		}
		else
			playNow.Add(id);
		return wanted;
	}

	private Result<int> HandleShuffle()
	{
		var items = state.Queue.ToArray();
		Random.Shared.Shuffle(items);
		Change(state with { Queue = [.. items] });
		return items.Length;
	}

	private Result<int> HandleClear()
	{
		var count = state.Queue.Count;
		// Whatever they are resolved to later is dropped.
		foreach (var item in state.Queue)
		{
			origins.Remove(item.Id);
			playNow.Remove(item.Id);
		}
		ForgetFailures();
		if (count > 0)
			Change(state with { Queue = [] });
		return count;
	}

	private Result<PlayerView> HandleRepeat(RepeatMode mode)
	{
		Change(state with { Player = state.Player with { Repeat = mode } });
		return state.Player;
	}

	private Result<QueueItem> HandleRemove(Guid id, string? onlyOf)
	{
		if (state.Player.Current is { } current && current.Id == id)
		{
			if (!IsOf(current, onlyOf))
				return Refusal.NotOwnItem;
			held = false;
			Advance(state.Queue, state.Played);
			return current;
		}
		if (state.Queue.Find(item => item.Id == id) is not { } removed)
			return Refusal.ItemNotFound;
		if (!IsOf(removed, onlyOf))
			return Refusal.NotOwnItem;
		// Whatever it is resolved to later is dropped.
		origins.Remove(id);
		playNow.Remove(id);
		Change(state with { Queue = state.Queue.Remove(removed) });
		return removed;
	}

	private Result<PlayerView> HandleVolume(int volume)
	{
		if (volume is < 0 or > PlayerView.MaxVolume)
			return Refusal.InvalidVolume;
		Audio.Volume = volume;
		Change(state with { Player = state.Player with { Volume = volume } });
		return state.Player;
	}

	private Result<QueueItem> HandleMove(Guid id, int position)
	{
		if (position < 0)
			return Refusal.InvalidPosition;
		var index = state.Queue.FindIndex(item => item.Id == id);
		if (index < 0)
			return Refusal.ItemNotFound;
		var moved = state.Queue[index];
		var to = Math.Min(position, state.Queue.Count - 1);
		if (to != index)
			Change(state with { Queue = state.Queue.RemoveAt(index).Insert(to, moved) });
		return moved;
	}

	/// <summary>
	/// What plays goes on at once from there, with the stream it plays from while that is young enough. What is paused
	/// stays paused and goes on from there when it is resumed.
	/// </summary>
	private Result<PlayerView> HandleSeek(Guid current, TimeSpan position)
	{
		if (state.Player.Current is not { } item || item.Id != current)
			return Refusal.NotCurrent;
		if (item.Track?.Duration is not { } duration || position < TimeSpan.Zero || position > duration)
			return Refusal.InvalidPosition;
		// If the stream breaks off, that is somewhere else than before.
		retried = false;
		switch (state.Player.State)
		{
		case PlayerState.Playing or PlayerState.Starting:
			if (playing is not null)
				StopAudio();
			GoOn(item, position, KnownStreamOf(item));
			break;

		case PlayerState.Paused:
			// The source that waits would go on where it was paused.
			if (playing is not null)
				StopAudio();
			Change(state with { Player = state.Player with { Position = position } });
			break;
		}
		return state.Player;
	}

	/// <summary>
	/// Also when paused: the next item plays, or one further on. When nothing plays, the queue starts. The items in between
	/// count as played.
	/// </summary>
	private Result<PlayerView> HandleSkip(Guid? current, string? onlyOf, int count)
	{
		if (state.Player.Current?.Id != current)
			return Refusal.NotCurrent;
		if (state.Player.Current is { } playing && !IsOf(playing, onlyOf))
			return Refusal.NotOwnItem;
		if (current is null && state.Queue.IsEmpty)
			return Refusal.QueueEmpty;
		if (count > 1 && state.Queue.Count < count)
			return Refusal.ItemNotFound;
		var between = state.Queue.Take(count - 1).ToList();
		if (!between.TrueForAll(item => IsOf(item, onlyOf)))
			return Refusal.NotOwnItem;
		held = false;
		var (queue, played) = WithoutCurrent(state.Queue.RemoveRange(0, between.Count));
		foreach (var item in between)
		{
			if (item.IsResolved)
			{
				(queue, played) = Passed(item, queue, played);
				continue;
			}
			// Nobody can go back to it. Whatever it is resolved to later is dropped.
			origins.Remove(item.Id);
			playNow.Remove(item.Id);
		}
		Advance(queue, played);
		return state.Player;
	}

	/// <param name="requester">The ID of a requester; <c>null</c> for anyone.</param>
	private static bool IsOf(QueueItem item, string? requester) => requester is null || item.RequestedBy.Id == requester;

	private void OnStreamOpened(TrackStart start, IAudioSource source, ItemStream stream)
	{
		if (start != starting)
		{
			source.Dispose();
			return;
		}
		starting = null;
		usedStreams.RemoveAll(used => used.Item == stream.Item);
		usedStreams.Add(stream);
		if (usedStreams.Count > MaxUsedStreams)
			usedStreams.RemoveAt(0);
		playing = source;
		playingFrom = start.From;
		if (stream.Stream.Result?.Artist is { } artist && artist != state.Player.Artist)
			Change(state with { Player = state.Player with { Artist = artist } });
		Audio.Play(source);
	}

	private void OnStreamFailed(TrackStart start, MediaFailure failure)
	{
		if (start != starting)
			return;
		starting = null;
		if (failure.Problem == MediaProblem.NoAudio && IsAtEnd(start.Item, start.From, SilentEnd))
			OnTrackEnded(start.Item, repeats: true);
		else
			SkipBroken(start.Item, failure);
	}

	private void Handle(PlaybackEvent change)
	{
		if (change.Source != playing || state.Player.Current is not { Track: { } track } current)
			return;
		switch (change)
		{
		case PlaybackEvent.Started:
			// The bot did not stop because of what could not be played before this, so the channel hears of it now.
			if (!broken.IsEmpty)
				TellOfFailure(broken[0]);
			// It may have been paused right before its first audio was sent.
			if (state.Player.State == PlayerState.Starting)
				Change(state with { Player = state.Player with { State = PlayerState.Playing } });
			if (!announced)
			{
				announced = true;
				Announce(new ChatNotice.NowPlaying(track, current.RequestedBy.Name));
				Remember(new HistoryEntry(track.Title, track.Link, current.RequestedBy.Name, time.GetUtcNow()));
			}
			// Also after a new connection, which starts without a description.
			Describe(track.Title);
			break;

		case PlaybackEvent.Progressed(_, var played) when state.Player.State == PlayerState.Playing:
			if (played >= PlaysWell)
				OnPlaysWell();
			if (positionPublishedAt is { } published && time.GetElapsedTime(published) < PositionInterval)
				break;
			positionPublishedAt = time.GetTimestamp();
			Change(state with { Player = state.Player with { Position = playingFrom + played } });
			break;

		case PlaybackEvent.Ended(_, TrackEndReason.Error) when !retried:
			// Often only the stream address has expired; a fresh one goes on where it broke off.
			playing = null;
			retried = true;
			GoOn(current, state.Player.Position);
			break;

		case PlaybackEvent.Ended(_, TrackEndReason.Error):
			playing = null;
			SkipBroken(current, new MediaFailure(MediaProblem.StreamBroke, "The stream broke off."));
			break;

		case PlaybackEvent.Ended:
			playing = null;
			OnPlaysWell();
			// Something without any length would start again and again at once.
			OnTrackEnded(current, repeats: state.Player.Position > TimeSpan.Zero);
			break;
		}
	}

	/// <summary>The current item goes on from there; at its end, what comes after it.</summary>
	/// <param name="early">See <see cref="Start"/>.</param>
	private void GoOn(QueueItem current, TimeSpan from, ItemStream? early = null)
	{
		if (IsAtEnd(current, from, LastMoment))
			OnTrackEnded(current, repeats: true);
		else
			Start(current, from, early);
	}

	/// <summary>Whether no more than this is left of the item from there on. Its start is never its end, however short it is.</summary>
	private static bool IsAtEnd(QueueItem item, TimeSpan from, TimeSpan left) =>
		from > TimeSpan.Zero && item.Track?.Duration is { } duration && duration - from <= left;

	/// <summary>The current item has played to its end: it starts again, if it repeats, or the next one plays.</summary>
	/// <param name="repeats">Whether it may play again by itself.</param>
	private void OnTrackEnded(QueueItem current, bool repeats)
	{
		if (repeats && state.Player.Repeat == RepeatMode.One)
		{
			retried = false;
			Start(current, TimeSpan.Zero, KnownStreamOf(current));
		}
		else
			PlayNext(repeats);
	}

	private void Remember(HistoryEntry entry)
	{
		var all = history.Insert(0, entry);
		history = all.Count > HistoryEntry.MaxEntries ? all.RemoveRange(HistoryEntry.MaxEntries, all.Count - HistoryEntry.MaxEntries) : all;
		storingHistory = StoreHistoryAsync(storingHistory, entry);
	}

	private async Task StoreHistoryAsync(Task previous, HistoryEntry entry)
	{
		await previous;
		await Task.Run(() => storage.AddToHistory(entry));
	}

	/// <summary>The current item goes on where it was, or the queue starts.</summary>
	private void OnConnected()
	{
		if (state.Player.State == PlayerState.Paused && resumeOnConnect)
		{
			resumeOnConnect = false;
			GoOn(state.Player.Current!, state.Player.Position);
		}
		else
			StartIfIdle();
	}

	/// <summary>Nothing plays while the bot is not connected; what played goes on after it connected again.</summary>
	private void OnDisconnected()
	{
		if (state.Player.State is PlayerState.Starting or PlayerState.Playing)
		{
			resumeOnConnect = true;
			Hold();
		}
		// A stream that waits for long expires; a fresh one is taken when it goes on.
		if (playing is not null)
			StopAudio();
	}

	/// <summary>Pauses the current item where it is.</summary>
	private void Hold()
	{
		CancelStart();
		if (playing is not null)
			Audio.Paused = true;
		Change(state with { Player = state.Player with { State = PlayerState.Paused } });
	}

	/// <summary>Starts the queue, unless the player was stopped.</summary>
	private void StartIfIdle()
	{
		if (state.Player.State == PlayerState.Idle && !held)
			PlayNext();
	}

	/// <summary>The current item, if there is one, has played, and the queue goes on.</summary>
	/// <param name="repeats">Whether the current item may play again by itself.</param>
	private void PlayNext(bool repeats = true)
	{
		var (queue, played) = WithoutCurrent(state.Queue, repeats);
		Advance(queue, played);
	}

	/// <summary>The playlist once the current item has played. While everything repeats, it also plays again at the end.</summary>
	private (ImmutableList<QueueItem> Queue, ImmutableList<QueueItem> Played) WithoutCurrent(ImmutableList<QueueItem> queue,
		bool repeats = true) =>
		state.Player.Current is { } current ? Passed(current, queue, state.Played, repeats) : (queue, state.Played);

	/// <summary>The playlist once this item, which is not in the queue any more, counts as played.</summary>
	private (ImmutableList<QueueItem> Queue, ImmutableList<QueueItem> Played) Passed(QueueItem passed, ImmutableList<QueueItem> queue,
		ImmutableList<QueueItem> played, bool repeats = true)
	{
		played = played.RemoveAll(item => item.Id == passed.Id).Add(passed);
		if (played.Count > BotState.MaxPlayed)
			played = played.RemoveRange(0, played.Count - BotState.MaxPlayed);
		return (repeats && state.Player.Repeat == RepeatMode.All ? queue.Add(passed) : queue, played);
	}

	/// <summary>
	/// Makes this the playlist and starts the first item of the queue instead of the current one, if it can start; otherwise
	/// nothing plays.
	/// </summary>
	private void Advance(ImmutableList<QueueItem> queue, ImmutableList<QueueItem> played)
	{
		if (state.Connection.State == ConnectionState.Connected && queue.FirstOrDefault() is { IsResolved: true } next)
		{
			if (playing is not null)
				StopAudio();
			retried = false;
			announced = false;
			// Its stream may be on its way already; then the start waits for it instead of asking again. One of another item
			// is kept as long as that plays next.
			var early = KnownStreamOf(next);
			if (nextStream is { } fetched && fetched.Fits(next.Id, time))
			{
				early = fetched;
				nextStream = null;
			}
			var from = brokeOffAt is { } broke && broke.Item == next.Id ? broke.Position : TimeSpan.Zero;
			brokeOffAt = null;
			Change(state with { Queue = queue.RemoveAt(0), Played = played });
			Start(next, from, early);
			return;
		}
		if (queue.IsEmpty)
		{
			// Nothing is left to try.
			if (MayPlayLater)
			{
				GiveUp(queue, played);
				return;
			}
			ForgetFailures();
		}
		if (state.Player.State == PlayerState.Idle)
			Change(state with { Queue = queue, Played = played });
		else
			GoIdle(queue, played);
	}

	/// <summary>Gets a stream for the item and plays it from there once it is open.</summary>
	/// <param name="early">A stream that was got before; <c>null</c> to get a fresh one.</param>
	private void Start(QueueItem item, TimeSpan from, ItemStream? early = null)
	{
		CancelStart();
		stopped = null;
		starting = new TrackStart(item, from, early);
		positionPublishedAt = null;
		var artist = state.Player.Current?.Id == item.Id ? state.Player.Artist : item.Track?.Artist;
		Change(state with { Player = state.Player with { State = PlayerState.Starting, Current = item, Position = from, Artist = artist } });
		_ = OpenAsync(starting);
	}

	/// <summary>The stream the item played from last, while it is young enough to be used again.</summary>
	private ItemStream? KnownStreamOf(QueueItem item) => usedStreams.Find(stream => stream.Fits(item.Id, time));

	/// <summary>
	/// Gets the stream of the item that plays next while the current one plays, so that a skip or the end of the current
	/// one does not wait for it. Gives it up when another item comes next, nothing plays, or it got too old. One that
	/// could not be got is not asked for again; its start asks once more.
	/// </summary>
	private void FetchNextStream()
	{
		var next = state.Player.State == PlayerState.Idle ? null : state.Queue.FirstOrDefault();
		if (nextStream is { } fetched && (next is null || !fetched.Fits(next.Id, time)))
		{
			fetched.Cancel();
			nextStream = null;
		}
		if (nextStream is null && state.Player.State == PlayerState.Playing && next is { IsResolved: true }
			&& KnownStreamOf(next) is null)
			nextStream = FetchStream(next);
	}

	private ItemStream FetchStream(QueueItem item) => FetchStream(item, null, time.GetTimestamp());

	/// <param name="found">The stream, if it is known already and has only to be measured.</param>
	/// <param name="since">See <see cref="ItemStream.Since"/>.</param>
	private ItemStream FetchStream(QueueItem item, StreamInfo? found, long since)
	{
		var cancellation = new CancellationTokenSource();
		return new ItemStream(item.Id, FetchStreamAsync(item, found, cancellation.Token), since, cancellation);
	}

	/// <returns><c>null</c> when it could not be got or was given up.</returns>
	private async Task<StreamInfo?> FetchStreamAsync(QueueItem item, StreamInfo? found, CancellationToken cancellationToken)
	{
		await LeaveTheLoop(Task.CompletedTask);
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
		try
		{
			var track = item.Track!;
			if (found is null && media.Of(track) is { } source)
				found = await GetStreamAsync(source, track, cancellation.Token);
			return found is null ? null : await Measured(track, found, cancellation.Token);
		}
		catch (Exception)
		{
			// Its start gets a fresh one, and says what is wrong when that fails too.
			return null;
		}
	}

	private async Task<StreamInfo> GetStreamAsync(IMediaSource source, TrackInfo track, CancellationToken cancellationToken)
	{
		using var turn = await media.Turn(playsNext: true, cancellationToken);
		return await source.GetStreamAsync(track, cancellationToken);
	}

	/// <summary>The stream with how loud it is. A live stream, which has no duration, cannot be heard to its end before.</summary>
	private async Task<StreamInfo> Measured(TrackInfo track, StreamInfo stream, CancellationToken cancellationToken) =>
		track.Duration is null ? stream : await audioSources.MeasureAsync(stream, cancellationToken);

	/// <summary>What to keep of the current item, so that it goes on there after a restart of the server.</summary>
	private CurrentItem? CurrentItemToKeep() => state.Player switch
	{
		{ Current: null } => null,
		{ State: PlayerState.Playing, Current: var item, Position: var position } =>
			new CurrentItem(item.Id, TimeSpan.FromTicks(position.Ticks - position.Ticks % StoredPositionStep.Ticks), false),
		{ Current: var item, Position: var position, State: var current } =>
			new CurrentItem(item.Id, position, current == PlayerState.Paused && !resumeOnConnect),
	};

	/// <summary>Stops getting a stream for the current item, if that is under way.</summary>
	private void CancelStart()
	{
		starting?.Cancel();
		starting = null;
	}

	/// <summary>Nothing plays any more, and this is the playlist.</summary>
	private void GoIdle(ImmutableList<QueueItem> queue, ImmutableList<QueueItem> played)
	{
		CancelStart();
		StopAudio();
		Change(state with { Queue = queue, Played = played, Player = state.Player.ToIdle() });
		Describe("");
	}

	private void StopAudio()
	{
		playing = null;
		Audio.Stop();
	}

	/// <summary>Gets a fresh stream for the item and opens its audio. Whatever runs for it is ended when the start is given up.</summary>
	private async Task OpenAsync(TrackStart start)
	{
		await LeaveTheLoop(Task.CompletedTask);
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(start.Cancelled, stopping.Token);
		IAudioSource? opened = null;
		BotMessage result;
		try
		{
			var track = start.Item.Track!;
			var source = media.Of(track) ?? throw new MediaException(MediaProblem.NotPlayable, "The source of this track is gone.");
			var (stream, since) = start.Early is { } early ? (await early.Stream.WaitAsync(cancellation.Token), early.Since) : (null, 0);
			if (stream is not null)
			{
				try
				{
					opened = await audioSources.OpenAsync(stream, start.From, cancellation.Token);
				}
				catch (MediaException)
				{
					// It may have expired after all; a fresh one says whether the track can be played.
				}
			}
			if (opened is null)
			{
				since = time.GetTimestamp();
				var fresh = await GetStreamAsync(source, track, cancellation.Token);
				// The track is as loud as before, wherever it is read.
				stream = stream?.Loudness is { } loudness
					? fresh with { Loudness = loudness }
					: await Measured(track, fresh, cancellation.Token);
				opened = await audioSources.OpenAsync(stream, start.From, cancellation.Token);
			}
			result = new BotMessage.StreamOpened(start, opened, ItemStream.Known(start.Item.Id, stream!, since));
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			return;
		}
		catch (Exception e)
		{
			result = new BotMessage.StreamFailed(start, MediaFailure.Of(e));
		}
		if (!await Post(result))
			opened?.Dispose();
	}
}
