using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;

namespace Fossegrim.Core.Bots;

/// <summary>
/// One bot as an actor: its loop handles one message at a time, and nothing else changes the state of the bot.
/// The loop never waits; slow work runs beside it and reports back with a message.
/// The <see cref="BotManager"/> runs the loop and starts it again when it crashes.
/// </summary>
internal sealed partial class Bot
{
	private const int MailboxCapacity = 1000;
	private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
	private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan StableConnection = TimeSpan.FromSeconds(60);

	private readonly IBotStorage storage;
	private readonly IVoiceConnection voice;
	private readonly IBotEventSink events;
	private readonly IBotErrorReport errors;
	private readonly MediaSources media;
	private readonly IAudioSourceFactory audioSources;
	private readonly IChatTexts texts;
	private readonly IServerSettingsStore settings;
	private readonly TimeProvider time;
	private readonly Channel<BotMessage> mailbox = Channel.CreateBounded<BotMessage>(
		new BoundedChannelOptions(MailboxCapacity) { SingleReader = true });
	private readonly CancellationTokenSource stopping = new();

	// Written by the loop only. Everyone may read the current ones, because the objects never change.
	private volatile BotState state;
	private volatile BotConfiguration configuration;

	// The last change of the configuration that was started, and the configuration it leads to. The next change waits for it.
	private Task<BotConfiguration> configuring;

	// The attempt the state is about, or the next one while the bot waits to try again.
	// Null when the bot is not connected and does not try to.
	private ConnectionAttempt? attempt;

	// How long the bot waits before it tries again the next time.
	private TimeSpan retryDelay = FirstRetryDelay;

	// When the current connection was established, as a timestamp of the clock.
	private long? connectedAt;

	// Whether the bot is supposed to be connected, also after a restart of the server.
	private bool shouldConnect;

	// Where someone moved the bot to. The bot goes back there when it connects again by itself.
	private string? lastChannel;

	// What was last given to be stored of the two above, and the storing of it. The next one waits for it, and then
	// stores what was given last, so that a slow disk is one write behind at most and not every change since.
	private volatile BotRuntime storedRuntime;
	private Task storingRuntime = Task.CompletedTask;

	// What the storing wrote last. Only the storing uses it, one after the other.
	private BotRuntime? writtenRuntime;

	// The last thing that was started on the voice connection. It never fails, and the next thing waits for it.
	private Task voiceWork = Task.CompletedTask;

	// The attempt whose connection the voice connection currently raises events about.
	private volatile ConnectionAttempt? openAttempt;

	/// <param name="runtime">What the bot was doing when the server stopped last.</param>
	/// <param name="playlist">The playlist as it was when the server stopped last, with the item that played first in the queue.</param>
	/// <param name="history">The last played tracks, newest first.</param>
	/// <param name="chatReceived">Hears every chat message to the bot, on any thread.</param>
	public Bot(Guid id, BotConfiguration configuration, BotRuntime runtime, StoredPlaylist playlist,
		IReadOnlyList<HistoryEntry> history, IBotStorage storage, IVoiceConnection voice, BotDependencies dependencies, Action<Guid, ChatMessage> chatReceived)
	{
		Id = id;
		this.configuration = configuration;
		this.storage = storage;
		this.voice = voice;
		(events, errors, media, audioSources, texts, settings, time) = dependencies;
		configuring = Task.FromResult(configuration);
		(shouldConnect, lastChannel, var volume, var current, var repeat) = storedRuntime = runtime;
		// Stored as it is from the first message on, so that the next start of the server knows it was not connected.
		shouldConnect &= configuration.Settings.ConnectOnStart;
		var player = new PlayerView(PlayerState.Idle, null, Math.Clamp(volume, 0, PlayerView.MaxVolume)) { Repeat = repeat };
		var waiting = playlist.Queue.ToImmutableList();
		// The item that played goes on where it was, as after a lost connection: by itself once the bot is connected,
		// unless someone had paused it.
		if (current is not null && waiting is [{ IsResolved: true } first, ..] && first.Id == current.Item)
		{
			player = player with { State = PlayerState.Paused, Current = first, Position = current.Position };
			waiting = waiting.RemoveAt(0);
			resumeOnConnect = !current.PausedByUser;
			announced = true;
		}
		state = new BotState(id, 1, configuration.Settings.Nickname, new BotConnection(ConnectionState.Stopped), player, waiting,
			playlist.Played.ToImmutableList());
		storedPlaylist = (state.Player.Current, broken, state.Queue, state.Played);
		this.history = [.. history];
		voice.ConnectionChanged += OnConnectionChanged;
		voice.MessageReceived += message => chatReceived(id, message);
		voice.Audio.Changed += change => _ = Post(new BotMessage.PlaybackChanged(change));
	}

	public Guid Id { get; }

	public BotState State => state;

	/// <inheritdoc cref="IVoiceConnection.Ping"/>
	public TimeSpan? Ping => voice.Ping;

	public BotConfiguration Configuration => configuration;

	public Task<Result<BotState>> Connect() => Ask(new BotMessage.Connect());

	public Task<Result<BotState>> Disconnect() => Ask(new BotMessage.Disconnect());

	/// <summary>Takes effect with the next connection.</summary>
	public async Task<Result<BotConfigurationView>> Configure(Func<BotConfiguration, BotConfiguration> change) =>
		(await Ask(new BotMessage.Configure(change))).Then<BotConfigurationView>(changed => changed.View);

	/// <summary>Asks the voice connection beside the loop, which only knows them while connected.</summary>
	public Task<Result<IReadOnlyList<ServerGroup>>> ServerGroups() => AskVoice(voice.ServerGroupsAsync);

	/// <inheritdoc cref="ServerGroups"/>
	public Task<Result<IReadOnlyList<VoiceUser>>> OnlineUsers() => AskVoice(voice.OnlineUsersAsync);

	/// <summary>Goes to the channel a user is in. The voice connection reports the new channel like any other move.</summary>
	/// <param name="clientId">See <see cref="ChatSender.ClientId"/>.</param>
	public Task<Result<BotState>> Join(string clientId) => Move(cancellation => voice.JoinUserAsync(clientId, cancellation));

	/// <summary>Goes back to the channel of the settings.</summary>
	public Task<Result<BotState>> GoHome()
	{
		var (settings, secrets, _) = configuration;
		return Move(cancellation => voice.JoinChannelAsync(settings.Channel, secrets.ChannelPassword, cancellation));
	}

	private async Task<Result<BotState>> Move(Func<CancellationToken, Task> move)
	{
		try
		{
			return await AskVoice(async cancellation =>
			{
				await move(cancellation);
				return state;
			});
		}
		catch (VoiceConnectionException)
		{
			return Refusal.ChannelNotJoined;
		}
	}

	private async Task<Result<T>> AskVoice<T>(Func<CancellationToken, Task<T>> ask)
	{
		if (state.Connection.State != ConnectionState.Connected)
			return Refusal.NotConnected;
		using var timeout = new CancellationTokenSource(ReplyTimeout, time);
		try
		{
			return new Result<T>.Ok(await ask(timeout.Token));
		}
		catch (OperationCanceledException) when (timeout.IsCancellationRequested)
		{
			return Refusal.NoAnswer;
		}
	}

	/// <summary>Makes the loop leave the server and end. The bot is of no use afterwards.</summary>
	public Task Stop()
	{
		mailbox.Writer.TryComplete();
		return stopping.CancelAsync();
	}

	private async Task<Result<T>> Ask<T>(BotMessage.Command<T> command)
	{
		if (!mailbox.Writer.TryWrite(command))
			return Refusal.MailboxFull;
		try
		{
			return await command.Reply.Task.WaitAsync(ReplyTimeout, time);
		}
		catch (TimeoutException)
		{
			return Refusal.NoAnswer;
		}
	}

	/// <summary>For everything that must not get lost. Waits for room in the mailbox, so never for the loop itself to wait on.</summary>
	/// <returns>Whether the bot will handle the message; not when it is stopping.</returns>
	private async Task<bool> Post(BotMessage message)
	{
		try
		{
			await mailbox.Writer.WriteAsync(message);
			return true;
		}
		catch (ChannelClosedException)
		{
			return false;
		}
	}

	/// <summary>
	/// Handles messages until the bot is stopped. Throws when a message could not be handled; then it may be run again,
	/// which goes on where the crash left the bot, as far as that is safe.
	/// </summary>
	/// <param name="failure">Why the bot fails instead of going on.</param>
	public async Task RunAsync(string? failure)
	{
		// What a crash left of the connection.
		if (attempt is not null)
		{
			attempt.Cancel();
			attempt = null;
			voiceWork = DisconnectAsync(voiceWork);
		}
		if (failure is not null)
		{
			shouldConnect = false;
			EndConnection(new BotConnection(ConnectionState.Failed, failure));
		}
		else if (shouldConnect)
			StartConnection();
		StartPlayback();
		Store();
		try
		{
			await foreach (var message in mailbox.Reader.ReadAllAsync(stopping.Token))
			{
				HandleSafely(message);
				FetchNextStream();
				Store();
			}
		}
		catch (OperationCanceledException) when (stopping.IsCancellationRequested)
		{
			// Asked to stop.
		}
		// The bot is still supposed to be connected when the server starts again, and what played goes on where it is.
		EndConnection(new BotConnection(ConnectionState.Stopped));
		Store();
		await StopPlaybackAsync();
		await voiceWork;
		await configuring;
		await storingRuntime;
	}

	/// <summary>Lets a caller that waits know of a crash.</summary>
	private void HandleSafely(BotMessage message)
	{
		try
		{
			Handle(message);
		}
		catch (Exception e)
		{
			message.Fail(e);
			throw;
		}
	}

	private void Handle(BotMessage message)
	{
		switch (message)
		{
		case BotMessage.Connect connect:
			shouldConnect = true;
			if (attempt is null)
			{
				retryDelay = FirstRetryDelay;
				lastChannel = null;
				StartConnection();
			}
			connect.Reply.SetResult(state);
			break;

		case BotMessage.Disconnect disconnect:
			shouldConnect = false;
			EndConnection(new BotConnection(ConnectionState.Stopped));
			disconnect.Reply.SetResult(state);
			break;

		case BotMessage.Configure configure:
			configuring = ConfigureAsync(configuring, configure);
			break;

		case BotMessage.Configured(var changed, var command):
			if (changed.Settings.Channel != configuration.Settings.Channel
				|| !changed.Settings.IsSameServer(configuration.Settings))
				lastChannel = null;
			Change(changed);
			command.Reply.SetResult(changed);
			break;

		case BotMessage.Connected(var connected, var channelProblem) when connected == attempt:
			connectedAt = time.GetTimestamp();
			Change(state with { Connection = new BotConnection(ConnectionState.Connected, ChannelProblem: channelProblem) { Since = connectedAt } });
			OnConnected();
			break;

		case BotMessage.ConnectionChanged(var changed, var change) when changed == attempt:
			Handle(change);
			break;

		case BotMessage.RetryDue(var due) when due == attempt:
			StartConnection(due);
			break;

		case BotMessage.Enqueue enqueue:
			Handle(enqueue);
			break;

		case BotMessage.Play play:
			play.Reply.SetResult(HandlePlay());
			break;

		case BotMessage.Pause pause:
			pause.Reply.SetResult(HandlePause());
			break;

		case BotMessage.Stop stop:
			stop.Reply.SetResult(HandleStop());
			break;

		case BotMessage.Previous previous:
			previous.Reply.SetResult(HandlePrevious());
			break;

		case BotMessage.Jump(var item) jump:
			jump.Reply.SetResult(HandleJump(item));
			break;

		case BotMessage.Shuffle shuffle:
			shuffle.Reply.SetResult(HandleShuffle());
			break;

		case BotMessage.Clear clear:
			clear.Reply.SetResult(HandleClear());
			break;

		case BotMessage.SetRepeat(var mode) command:
			command.Reply.SetResult(HandleRepeat(mode));
			break;

		case BotMessage.Remove(var item, var onlyOf) remove:
			remove.Reply.SetResult(HandleRemove(item, onlyOf));
			break;

		case BotMessage.SetVolume(var volume) command:
			command.Reply.SetResult(HandleVolume(volume));
			break;

		case BotMessage.Move(var item, var position) move:
			move.Reply.SetResult(HandleMove(item, position));
			break;

		case BotMessage.Seek(var current, var position) seek:
			seek.Reply.SetResult(HandleSeek(current, position));
			break;

		case BotMessage.Skip skip:
			skip.Reply.SetResult(HandleSkip(skip.Current, skip.OnlyOf, skip.Count));
			break;

		case BotMessage.Answer(var target, var notice):
			Tell(target, notice);
			break;

		case BotMessage.Resolved(var item, var found, var limit, var since):
			OnResolved(item, found, limit, since);
			break;

		case BotMessage.NotResolved(var item, var reason):
			OnNotResolved(item, reason);
			break;

		case BotMessage.StreamOpened(var start, var source, var stream):
			OnStreamOpened(start, source, stream);
			break;

		case BotMessage.StreamFailed(var start, var reason):
			OnStreamFailed(start, reason);
			break;

		case BotMessage.PlaybackChanged(var change):
			Handle(change);
			break;
		}
	}

	private void Handle(ConnectionEvent change)
	{
		switch (change)
		{
		case ConnectionEvent.Lost(ConnectionFailure.Transient, var reason):
			Retry(reason);
			break;

		case ConnectionEvent.Lost(_, var reason):
			// Trying again cannot help.
			shouldConnect = false;
			EndConnection(new BotConnection(ConnectionState.Failed, reason));
			break;

		case ConnectionEvent.Moved(var channel):
			lastChannel = channel;
			Change(state with { Connection = state.Connection with { ChannelProblem = null } });
			break;

		default:
			throw new ArgumentOutOfRangeException(nameof(change), change, "The voice connection reported something unknown.");
		}
	}

	private void StartConnection(ConnectionAttempt? next = null)
	{
		attempt = next ?? new ConnectionAttempt();
		Change(state with { Connection = new BotConnection(ConnectionState.Connecting) });
		voiceWork = ConnectAsync(voiceWork, attempt, configuration, lastChannel);
	}

	/// <summary>Closes what is left of the connection and tries again after a while.</summary>
	private void Retry(string reason)
	{
		if (connectedAt is { } since && time.GetElapsedTime(since) >= StableConnection)
			retryDelay = FirstRetryDelay;
		var next = new ConnectionAttempt();
		// Started before anyone can see the new state, so that a clock that is moved on afterwards reaches it.
		var delay = Task.Delay(retryDelay, time, next.Cancelled);
		EndConnection(new BotConnection(ConnectionState.Backoff, reason));
		attempt = next;
		_ = RetryAsync(delay, next);
		retryDelay = retryDelay * 2 < LongestRetryDelay ? retryDelay * 2 : LongestRetryDelay;
	}

	private async Task RetryAsync(Task delay, ConnectionAttempt next)
	{
		try
		{
			await delay;
			await Post(new BotMessage.RetryDue(next));
		}
		catch (OperationCanceledException)
		{
			// The bot does not try any more.
		}
	}

	/// <summary>Makes sure that nothing is left of the connection, whatever state it was in.</summary>
	private void EndConnection(BotConnection next)
	{
		attempt?.Cancel();
		attempt = null;
		connectedAt = null;
		voiceWork = DisconnectAsync(voiceWork);
		Change(state with { Connection = next });
		OnDisconnected();
	}

	/// <summary>
	/// The only place where the state changes. Each part that changes raises the version and is published on its own.
	/// </summary>
	private void Change(BotState next)
	{
		if (next.Connection != state.Connection || next.Nickname != state.Nickname)
		{
			state = state with { Connection = next.Connection, Nickname = next.Nickname, Version = state.Version + 1 };
			events.Publish(new BotEvent.StateChanged(state));
		}
		if (next.Queue != state.Queue || next.Played != state.Played)
		{
			state = state with { Queue = next.Queue, Played = next.Played, Version = state.Version + 1 };
			events.Publish(new BotEvent.PlaylistChanged(Id, state.Version, state.Queue, state.Played));
		}
		if (next.Player != state.Player)
		{
			var moved = next.Player with { Position = state.Player.Position } == state.Player;
			state = state with { Player = next.Player, Version = state.Version + 1 };
			events.Publish(moved && state.Player.Current is { } current
				? new BotEvent.PositionChanged(Id, state.Version, current.Id, state.Player.Position)
				: new BotEvent.NowPlayingChanged(Id, state.Version, state.Player));
		}
	}

	/// <summary>The only place where the configuration changes. It counts as a change of the state version too.</summary>
	private void Change(BotConfiguration next)
	{
		configuration = next;
		state = state with { Version = state.Version + 1 };
		events.Publish(new BotEvent.SettingsChanged(Id, state.Version, next.View));
		Change(state with { Nickname = next.Settings.Nickname });
	}

	private async Task<BotConfiguration> ConfigureAsync(Task<BotConfiguration> previous, BotMessage.Configure command)
	{
		var before = await previous;
		try
		{
			var after = command.Change(before);
			await Task.Run(() => storage.SaveConfiguration(after));
			await Post(new BotMessage.Configured(after, command));
			return after;
		}
		catch (Exception e)
		{
			command.Fail(e);
			return before;
		}
	}

	private void Store()
	{
		StoreRuntime();
		StorePlaylist();
	}

	private void StoreRuntime()
	{
		var current = new BotRuntime(shouldConnect, lastChannel, state.Player.Volume, CurrentItemToKeep(), state.Player.Repeat);
		if (current == storedRuntime)
			return;
		storedRuntime = current;
		storingRuntime = StoreRuntimeAsync(storingRuntime);
	}

	private async Task StoreRuntimeAsync(Task previous)
	{
		await previous;
		var runtime = storedRuntime;
		// A storing before this one took it already.
		if (runtime == writtenRuntime)
			return;
		writtenRuntime = runtime;
		await Task.Run(() => storage.SaveRuntime(runtime));
	}

	private async Task ConnectAsync(Task previous, ConnectionAttempt current, BotConfiguration target, string? lastChannel)
	{
		await LeaveTheLoop(previous);
		using var timeout = new CancellationTokenSource(ConnectTimeout, time);
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, current.Cancelled);
		try
		{
			var (settings, secrets, _) = target;
			if (secrets.Identity is not { } identity)
				throw new VoiceConnectionException("The bot has no identity.", ConnectionFailure.InvalidIdentity);
			openAttempt = current;
			var channelProblem = await voice.ConnectAsync(
				new ConnectionSettings(settings.ServerAddress, settings.Nickname, settings.Channel,
					identity, secrets.ServerPassword, secrets.ChannelPassword, lastChannel),
				cancellation.Token);
			await Post(new BotMessage.Connected(current, channelProblem));
		}
		catch (VoiceConnectionException e)
		{
			await PostLost(current, e.Failure, e.Message);
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			await PostLost(current, ConnectionFailure.Transient, "The server did not answer in time.");
		}
		catch (Exception e)
		{
			await PostLost(current, ConnectionFailure.Transient, $"Unexpected error ({e.GetType().Name}).");
		}
	}

	private Task PostLost(ConnectionAttempt attempt, ConnectionFailure failure, string reason) =>
		Post(new BotMessage.ConnectionChanged(attempt, new ConnectionEvent.Lost(failure, reason)));

	private async Task DisconnectAsync(Task previous)
	{
		await LeaveTheLoop(previous);
		using var timeout = new CancellationTokenSource(DisconnectTimeout, time);
		try
		{
			await voice.DisconnectAsync(timeout.Token);
		}
		catch (Exception)
		{
			// There is nothing more to do about a connection that does not close.
		}
	}

	/// <summary>
	/// Waits for the work before, and goes on beside the loop even when that is done already, so that the loop goes on at
	/// once whatever the voice connection does.
	/// </summary>
	private static ConfiguredTaskAwaitable LeaveTheLoop(Task previous) =>
		previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

	private void OnConnectionChanged(ConnectionEvent change)
	{
		if (openAttempt is { } current)
			_ = Post(new BotMessage.ConnectionChanged(current, change));
	}
}
