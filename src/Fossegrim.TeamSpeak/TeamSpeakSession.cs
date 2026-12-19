using System.Globalization;
using Fossegrim.Core.Bots;
using TSLib;
using TSLib.Full;
using TSLib.Helper;
using TSLib.Messages;
using TSLib.Scheduler;

namespace Fossegrim.TeamSpeak;

/// <summary>One TSLib client for one connection, with the thread all its calls have to run on.</summary>
internal sealed class TeamSpeakSession
{
	private readonly DedicatedTaskScheduler scheduler = new(Id.Null);
	private readonly TsFullClient client;
	private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource channelsKnown = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource<ConnectionEvent.Lost> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Action<ConnectionEvent> changed;
	private readonly Action<ChatMessage> messaged;

	private readonly Lock gate = new();

	// From being connected until being closed. Guarded by the gate.
	private bool reportsChanges;

	// What the server said when it made the bot leave. Used on the thread of the session only.
	private TeamSpeakFailures.Departure? departure;

	/// <param name="changed">Called when an established connection ends by itself, or when someone moves the bot.</param>
	/// <param name="messaged">Called for each chat message of someone else to the bot or into its channel.</param>
	public TeamSpeakSession(Action<ConnectionEvent> changed, Action<ChatMessage> messaged)
	{
		this.changed = changed;
		this.messaged = messaged;
		client = new TsFullClient(scheduler);
		client.OnEachTextMessage += (_, message) =>
		{
			if (ChatMessageOf(message) is { } received)
				OnMessage(received);
		};
		// Comes before the client handles its own leaving and raises OnDisconnected.
		client.OnClientLeftView += (_, views) =>
		{
			foreach (var view in views.Where(view => view.ClientId == client.ClientId))
				departure = new TeamSpeakFailures.Departure(view.InvokerName, view.ReasonMessage);
		};
		client.OnDisconnected += (_, e) => OnEnded(TeamSpeakFailures.Ended(e, departure));
		// The server announces the own client last, when it is in its channel.
		client.OnEachClientEnterView += (_, e) =>
		{
			if (e.ClientId == client.ClientId)
				entered.TrySetResult();
		};
		// The list of channels may come later than that.
		client.OnChannelListFinished += (_, _) => channelsKnown.TrySetResult();
		client.OnEachClientMoved += (_, e) =>
		{
			if (e.ClientId == client.ClientId)
				OnChanged(new ConnectionEvent.Moved(ChannelPath.Of(e.TargetChannelId.Value)));
		};
	}

	/// <inheritdoc cref="IVoiceConnection.Ping"/>
	public TimeSpan? Ping => client.Ping;

	/// <param name="channel">The channel to join when the bot is not in the one it connected to.</param>
	/// <param name="returnTo">The channel the data connect to, if it is not <paramref name="channel"/>.</param>
	/// <returns>Why the bot is neither in <paramref name="returnTo"/> nor in <paramref name="channel"/>.</returns>
	/// <exception cref="VoiceConnectionException">The server refused the connection or is gone.</exception>
	public async Task<string?> ConnectAsync(ConnectionDataFull data, string? channel, string? channelPassword,
		string? returnTo, CancellationToken cancellationToken)
	{
		_ = scheduler.InvokeAsync(() => StartAsync(data));
		await Task.WhenAny(Task.WhenAll(entered.Task, channelsKnown.Task), ended.Task).WaitAsync(cancellationToken);
		if (!ended.Task.IsCompleted)
		{
			var channelProblem = await scheduler.InvokeAsync(() => JoinAsync(channel, channelPassword, returnTo))
				.WaitAsync(cancellationToken);
			lock (gate)
			{
				if (!ended.Task.IsCompleted)
				{
					reportsChanges = true;
					return channelProblem;
				}
			}
		}
		var lost = await ended.Task;
		throw new VoiceConnectionException(lost.Reason, lost.Failure);
	}

	/// <exception cref="VoiceConnectionException">The server did not take the message.</exception>
	public Task SendChatAsync(ChatTarget target, string text) => Do(() => target switch
	{
		ChatTarget.Channel => client.SendChannelMessage(text),
		ChatTarget.User(var clientId) when ushort.TryParse(clientId, out var id) => client.SendPrivateMessage(text, new ClientId(id)),
		_ => throw new ArgumentOutOfRangeException(nameof(target), target, null),
	});

	/// <exception cref="VoiceConnectionException">The server did not take the description.</exception>
	public Task SetDescriptionAsync(string text) => Do(() => client.ChangeDescription(text));

	/// <exception cref="VoiceConnectionException">The user is gone, or the server does not let the bot into the channel.</exception>
	public async Task JoinUserAsync(string clientId)
	{
		var channel = await scheduler.InvokeAsync(() => Task.FromResult(
			ushort.TryParse(clientId, out var id) && client.Book.Clients.TryGetValue(new ClientId(id), out var user)
				? user.Channel
				: (ChannelId?)null));
		await MoveTo(channel ?? throw new VoiceConnectionException("The user is not on the server any more."), null);
	}

	/// <param name="channel">As in the settings of a bot; <c>null</c> for the default channel.</param>
	/// <exception cref="VoiceConnectionException">There is no such channel, or the server does not let the bot in.</exception>
	public async Task JoinChannelAsync(string? channel, string? password)
	{
		var wanted = await scheduler.InvokeAsync(() => Task.FromResult(channel is null
			? client.Book.Channels.Values.FirstOrDefault(found => found.IsDefault == true)?.Id
			: ChannelPath.Find(Channels(), channel) is { } id ? new ChannelId(id) : (ChannelId?)null));
		await MoveTo(wanted ?? throw new VoiceConnectionException("The channel does not exist."), password);
	}

	private Task MoveTo(ChannelId channel, string? password) => Do(async () =>
		client.Book.OwnChannel?.Id == channel ? R.Ok : await client.ClientMove(client.ClientId, channel, password));

	private List<ChannelPath.Channel> Channels() =>
		[.. client.Book.Channels.Values.Select(found => new ChannelPath.Channel(found.Id.Value, found.Parent.Value, found.Name))];

	/// <summary>The groups for users, in the order the server sorts them; not those for templates and server queries.</summary>
	public Task<IReadOnlyList<ServerGroup>> ServerGroupsAsync() => scheduler.InvokeAsync(() =>
		// The book keeps the ID as key only.
		Task.FromResult<IReadOnlyList<ServerGroup>>([.. client.Book.ServerGroups
			.Where(group => group.Value.GroupType == GroupType.Regular)
			.OrderBy(group => group.Value.SortId)
			.ThenBy(group => group.Key.Value)
			.Select(group => new ServerGroup(group.Key.Value.ToString(CultureInfo.InvariantCulture), group.Value.Name))]));

	/// <summary>
	/// The users the server told of, by nickname; an identity that is connected more than once under the nickname that
	/// comes first.
	/// </summary>
	public Task<IReadOnlyList<VoiceUser>> OnlineUsersAsync() => scheduler.InvokeAsync(() =>
		Task.FromResult<IReadOnlyList<VoiceUser>>([.. client.Book.Clients.Values
			.Where(user => user.Id != client.ClientId && user.ClientType == ClientType.Full && user.Uid is not null)
			.Select(user => new VoiceUser(user.Uid!.Value.Value, user.Name))
			.OrderBy(user => user.Nickname, StringComparer.OrdinalIgnoreCase)
			.ThenBy(user => user.UniqueId, StringComparer.Ordinal)
			.DistinctBy(user => user.UniqueId)]));

	/// <summary>Sends encoded audio into the channel. Called on the thread of the audio pipeline.</summary>
	public void SendVoice(ReadOnlySpan<byte> data, Codec codec)
	{
		try
		{
			client.SendAudio(data, codec);
		}
		catch (ObjectDisposedException)
		{
			// The session was just closed.
		}
	}

	/// <summary>Leaves the server and frees everything. Cancelling means not to wait for the server. Never throws.</summary>
	public async Task CloseAsync(CancellationToken cancellationToken)
	{
		lock (gate)
			reportsChanges = false;
		await scheduler.InvokeAsync(() => client.Disconnect())
			.WaitAsync(cancellationToken)
			.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		client.Dispose();
		try
		{
			scheduler.Dispose();
		}
		catch (ObjectDisposedException)
		{
			// Seen now and then after the server refused the connection: the thread of the scheduler had ended already.
		}
	}

	/// <summary>
	/// Reports errors that occur before anything was sent. TSLib does not complete the task when the server
	/// refuses the connection; then there is only the event.
	/// </summary>
	private async Task StartAsync(ConnectionDataFull data)
	{
		try
		{
			if (!(await client.Connect(data)).GetOk(out var error))
				OnEnded(TeamSpeakFailures.Refused(error));
		}
		catch (Exception e)
		{
			OnEnded(new ConnectionEvent.Lost(ConnectionFailure.Transient, $"Unexpected error ({e.GetType().Name})."));
		}
	}

	/// <summary>
	/// The server puts a client that cannot join the channel it connects to into the default channel, without an error.
	/// Moving it there tells why.
	/// </summary>
	private async Task<string?> JoinAsync(string? channel, string? channelPassword, string? returnTo)
	{
		var channels = Channels();
		var current = client.Book.OwnChannel?.Id.Value;
		if (returnTo is not null && ChannelPath.Find(channels, returnTo) is { } returned && returned == current)
			return null;
		if (channel is null)
			return null;
		if (ChannelPath.Find(channels, channel) is not { } wanted)
		{
			await JoinDefaultAsync(current);
			return "The channel does not exist.";
		}
		if (wanted == current)
			return null;
		var moved = await client.ClientMove(client.ClientId, new ChannelId(wanted), channelPassword);
		return moved.GetOk(out var error) ? null : $"The channel cannot be joined: {TeamSpeakFailures.TextOf(error)}.";
	}

	/// <summary>
	/// For a path whose last part is missing, some servers leave the client in the deepest channel of the path that exists
	/// instead of in the default channel.
	/// </summary>
	private async Task JoinDefaultAsync(ulong? current)
	{
		if (client.Book.Channels.Values.FirstOrDefault(found => found.IsDefault == true) is { } fallback && fallback.Id.Value != current)
			// When even this fails, the bot stays where the server put it; the problem is reported all the same.
			await client.ClientMove(client.ClientId, fallback.Id);
	}

	private async Task Do(Func<Task<E<CommandError>>> command)
	{
		var result = await scheduler.InvokeAsync(command);
		if (!result.GetOk(out var error))
			throw new VoiceConnectionException($"The server refused it: {TeamSpeakFailures.TextOf(error)}.");
	}

	/// <summary>Messages of others into the channel or to the bot; <c>null</c> for everything else.</summary>
	private ChatMessage? ChatMessageOf(TextMessage message)
	{
		if (message.InvokerId == client.ClientId || message.InvokerUid is not { } uid
			|| message.Target is not (TextMessageTargetMode.Private or TextMessageTargetMode.Channel))
			return null;
		// Only users who are in the channel of the bot can write into it.
		var inChannel = message.Target == TextMessageTargetMode.Channel;
		IReadOnlyList<string> groups = [];
		if (client.Book.Clients.TryGetValue(message.InvokerId, out var sender))
		{
			inChannel |= client.Book.OwnClient is { } own && sender.Channel == own.Channel;
			groups = [.. sender.ServerGroups.Select(group => group.Value.ToString(CultureInfo.InvariantCulture))];
		}
		return new ChatMessage(
			new ChatSender(message.InvokerId.Value.ToString(CultureInfo.InvariantCulture), uid.Value, message.InvokerName)
			{
				ServerGroups = groups,
				InChannelOfBot = inChannel,
			},
			message.Target == TextMessageTargetMode.Private,
			ChatText.WithoutLinkMarkup(message.Message));
	}

	private void OnMessage(ChatMessage message)
	{
		lock (gate)
		{
			if (!reportsChanges)
				return;
		}
		messaged(message);
	}

	private void OnEnded(ConnectionEvent.Lost lost)
	{
		lock (gate)
		{
			if (!ended.TrySetResult(lost) || !reportsChanges)
				return;
		}
		changed(lost);
	}

	private void OnChanged(ConnectionEvent change)
	{
		lock (gate)
		{
			if (!reportsChanges)
				return;
		}
		changed(change);
	}
}
