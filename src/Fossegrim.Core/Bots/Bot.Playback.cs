using System.Collections.Immutable;
using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>The queue and the player of the bot. Audio never passes through here; the bot only says what plays.</summary>
internal sealed partial class Bot
{
	private static readonly TimeSpan ChatTimeout = TimeSpan.FromSeconds(5);

	// Where to answer the requests that came by chat, for the items that are still being resolved.
	private readonly Dictionary<Guid, ChatOrigin> origins = [];

	// The items that play as soon as they are resolved, instead of what plays then.
	private readonly HashSet<Guid> playNow = [];

	// Whether the loop ran before, and so has crashed when it starts again.
	private bool ranBefore;

	// The last chat message or description that was started. The next one waits for it, so that they arrive in order.
	private Task chatWork = Task.CompletedTask;

	// What was last given to be stored of the playlist, and the storing of it. The next one waits for it, and then stores
	// what was given last, so that a slow disk is one write behind at most and not every change since.
	private (QueueItem? Current, ImmutableList<BrokenItem> Broken, ImmutableList<QueueItem> Queue, ImmutableList<QueueItem> Played)
		storedPlaylist;
	private volatile StoredPlaylist playlistToStore = StoredPlaylist.Empty;
	private Task storingPlaylist = Task.CompletedTask;

	// What the storing wrote last. Only the storing uses it, one after the other.
	private StoredPlaylist? writtenPlaylist;

	private IAudioPlayback Audio => voice.Audio;

	public async Task<Result<Guid>> Enqueue(string query, Placement placement, Requester by, ChatOrigin? origin) =>
		(await Ask(new BotMessage.Enqueue(query, placement, by, origin))).Then(enqueued => enqueued);

	/// <summary>Searches beside the loop. Nothing is added.</summary>
	/// <param name="term">A search term; a link is refused.</param>
	public async Task<Result<IReadOnlyList<TrackInfo>>> Search(string term, int maxItems)
	{
		if (media.Find(term) is not Result<SourceOfQuery>.Ok({ IsSearch: true } search))
			return Refusal.LinkNotAllowed;
		try
		{
			using var turn = await media.Turn(playsNext: false, stopping.Token);
			var found = await search.Source.ResolveAsync(search.Query, maxItems, stopping.Token);
			return found.Tracks.Count > 0 ? new Result<IReadOnlyList<TrackInfo>>.Ok(found.Tracks) : Refusal.SearchFailed;
		}
		catch (Exception)
		{
			return Refusal.SearchFailed;
		}
	}

	/// <summary>Writes in chat after what the bot is writing already; nothing when the bot has too much to do.</summary>
	public void Answer(ChatTarget target, ChatNotice notice) => mailbox.Writer.TryWrite(new BotMessage.Answer(target, notice));

	/// <summary>Called by the loop when it starts, also after a crash.</summary>
	private void StartPlayback()
	{
		Audio.Volume = state.Player.Volume;
		if (!ranBefore)
		{
			// The items that were being resolved when the server stopped are resolved again. The item that played then
			// waits where it was.
			ranBefore = true;
			foreach (var item in state.Queue.Where(item => !item.IsResolved))
				Resolve(item);
			return;
		}
		// After a crash, nobody knows how far the current item got; it plays again from its start.
		if (state.Player.Current is { } current)
		{
			CancelStart();
			StopAudio();
			Change(state with { Queue = state.Queue.Insert(0, current), Player = state.Player.ToIdle() });
		}
	}

	/// <summary>Called by the loop when it ends. The current item stays first in the stored queue.</summary>
	private async Task StopPlaybackAsync()
	{
		CancelStart();
		nextStream?.Cancel();
		nextStream = null;
		StopAudio();
		await chatWork;
		await storingPlaylist;
		await storingHistory;
	}

	private void Handle(BotMessage.Enqueue command)
	{
		var (query, placement, by, origin) = command;
		if (media.Find(query) is not Result<SourceOfQuery>.Ok({ Query: var link }))
		{
			command.Reply.SetResult(Refusal.LinkNotAllowed);
			return;
		}
		var item = new QueueItem(Guid.NewGuid(), link, new RequestedBy(by.Id, by.Name), null);
		if (origin is not null)
			origins[item.Id] = origin;
		if (placement == Placement.Now)
			playNow.Add(item.Id);
		Change(state with { Queue = placement == Placement.Last ? state.Queue.Add(item) : state.Queue.Insert(0, item) });
		Resolve(item);
		command.Reply.SetResult(item.Id);
	}

	/// <summary>
	/// One track takes the place of its item. The tracks of a playlist do so each with its own link. An item that someone
	/// wants to hear now plays instead of the current one, which counts as played.
	/// </summary>
	private void OnResolved(Guid id, Resolution found, int limit, long since)
	{
		var tracks = found.Tracks;
		var now = playNow.Remove(id);
		var stoppedSince = resolvingAtStop.Remove(id);
		var index = state.Queue.FindIndex(item => item.Id == id);
		if (index < 0)
			return;
		// Whoever adds something after a stop wants to hear it.
		held &= stoppedSince && !now;
		var requested = state.Queue[index];
		var resolved = tracks.Count == 1
			? [requested with { Track = tracks[0] }]
			: tracks.Take(limit)
				.Select((track, number) => requested with { Id = number == 0 ? id : Guid.NewGuid(), Link = track.Link, Track = track })
				.ToList();
		// It plays now or next, so its stream is not asked for again.
		if (found.Stream is { } stream && (now || index == 0))
		{
			nextStream?.Cancel();
			nextStream = FetchStream(resolved[0], stream, since);
		}
		// Who gave the link of a track knows which one it is.
		if (origins.Remove(id, out var origin) && (resolved.Count > 1 || !MediaSources.IsLink(requested.Link)))
		{
			if (resolved.Count > 1)
				Tell(origin.Answer, new ChatNotice.PlaylistAdded(resolved.Count, limit));
			else if (now)
				TellWhatStarts(origin.Answer, resolved[0].Track!);
			else
				Tell(origin.Answer, new ChatNotice.Added(resolved[0].Track!, index + 1));
		}
		if (now)
		{
			var (queue, played) = WithoutCurrent(state.Queue.RemoveAt(index));
			Advance(queue.InsertRange(0, resolved), played);
			return;
		}
		Change(state with { Queue = state.Queue.RemoveAt(index).InsertRange(index, resolved) });
		StartIfIdle();
	}

	private void OnNotResolved(Guid id, MediaFailure failure)
	{
		playNow.Remove(id);
		resolvingAtStop.Remove(id);
		if (state.Queue.Find(item => item.Id == id) is not { } item)
			return;
		Change(state with { Queue = state.Queue.Remove(item) });
		if (origins.Remove(id, out var origin))
			Tell(origin.Private, new ChatNotice.NotFound(item.Link, failure));
		events.Publish(new BotEvent.NotResolved(Id, state.Version, item, failure));
		// The item may have kept the items behind it from starting.
		StartIfIdle();
	}

	// Its place in the line is taken here, on the loop, so that the first link that was added is found first.
	private void Resolve(QueueItem item) => _ = ResolveAsync(item, media.Turn(playNow.Contains(item.Id), stopping.Token));

	private async Task ResolveAsync(QueueItem item, Task<IDisposable> itsTurn)
	{
		await LeaveTheLoop(Task.CompletedTask);
		BotMessage result;
		try
		{
			// Before anything can go wrong, so that the turn is always given on.
			using var turn = await itsTurn;
			// It may have been removed meanwhile.
			if (!state.Queue.Exists(queued => queued.Id == item.Id))
				return;
			if (media.Find(item.Link) is not Result<SourceOfQuery>.Ok((var source, var query, var isSearch)))
				throw new MediaException(MediaProblem.NotPlayable, "This link cannot be played any more.");
			// Of a search, only the first result is used.
			var limit = isSearch ? 1 : settings.Load().PlaylistLimit;
			var since = time.GetTimestamp();
			var found = await source.ResolveAsync(query, limit, stopping.Token);
			result = found.Tracks.Count > 0
				? new BotMessage.Resolved(item.Id, found, limit, since)
				: new BotMessage.NotResolved(item.Id, new MediaFailure(MediaProblem.NothingFound, "Nothing was found."));
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
			return;
		}
		catch (Exception e)
		{
			result = new BotMessage.NotResolved(item.Id, MediaFailure.Of(e));
		}
		await Post(result);
	}

	/// <summary>In the language the server settings have when it is written.</summary>
	/// <param name="target"><c>null</c> to tell nobody.</param>
	private void Tell(ChatTarget? target, ChatNotice notice)
	{
		if (target is not null)
			chatWork = SendAsync(chatWork, cancellation =>
				voice.SendChatAsync(target, texts.Format(notice, settings.Load().Language), cancellation));
	}

	/// <summary>Tells which track starts now, unless the channel reads that anyway when it does.</summary>
	private void TellWhatStarts(ChatTarget target, TrackInfo track) =>
		chatWork = SendAsync(chatWork, async cancellation =>
		{
			var (_, _, _, announces, language) = settings.Load();
			if (target is not ChatTarget.Channel || !announces)
				await voice.SendChatAsync(target, texts.Format(new ChatNotice.PlaysNow(track), language), cancellation);
		});

	/// <summary>Says in the channel what plays, unless that is turned off.</summary>
	private void Announce(ChatNotice.NowPlaying notice) =>
		chatWork = SendAsync(chatWork, async cancellation =>
		{
			if (settings.Load() is { NowPlayingMessage: true, Language: var language })
				await voice.SendChatAsync(ChatTarget.Channel.Instance, texts.Format(notice, language), cancellation);
		});

	private void Describe(string text) =>
		chatWork = SendAsync(chatWork, cancellation => voice.SetDescriptionAsync(text, cancellation));

	/// <summary>Runs off the loop, after what was sent before.</summary>
	private async Task SendAsync(Task previous, Func<CancellationToken, Task> send)
	{
		await LeaveTheLoop(previous);
		using var timeout = new CancellationTokenSource(ChatTimeout, time);
		try
		{
			await send(timeout.Token);
		}
		catch (Exception)
		{
			// The voice connection reports what it could not send; nothing more depends on it.
		}
	}

	private void StorePlaylist()
	{
		var now = (state.Player.Current, broken, state.Queue, state.Played);
		if (now == storedPlaylist)
			return;
		storedPlaylist = now;
		var queue = state.Queue.InsertRange(0, broken.Select(item => item.Item));
		playlistToStore = new StoredPlaylist(state.Player.Current is { } current ? queue.Insert(0, current) : queue, state.Played);
		storingPlaylist = StorePlaylistAsync(storingPlaylist);
	}

	private async Task StorePlaylistAsync(Task previous)
	{
		await previous;
		var playlist = playlistToStore;
		// A storing before this one took it already.
		if (ReferenceEquals(playlist, writtenPlaylist))
			return;
		writtenPlaylist = playlist;
		await Task.Run(() => storage.SavePlaylist(playlist));
	}
}
