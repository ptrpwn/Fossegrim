using System.Collections.Immutable;
using System.Threading.Channels;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;

namespace Fossegrim.Server.Tests;

/// <summary>Stands for all voice servers. Every bot gets its own connection.</summary>
internal sealed class FakeVoice : IVoiceConnectionFactory
{
	private ImmutableList<FakeVoiceConnection> connections = [];

	/// <summary>Whether every attempt to connect works at once, instead of the test deciding each.</summary>
	public bool ConnectsAtOnce { get; init; }

	/// <summary>The server groups that the voice servers of bots created from now on have.</summary>
	public IReadOnlyList<ServerGroup> ServerGroups { get; set; } = [];

	/// <summary>The users besides the bot on the voice servers of bots created from now on.</summary>
	public IReadOnlyList<VoiceUser> OnlineUsers { get; set; } = [];

	/// <summary>The connections of all bots in the order the bots were created in.</summary>
	public IReadOnlyList<FakeVoiceConnection> Connections => connections;

	/// <summary>The connection of the only bot.</summary>
	public FakeVoiceConnection Connection => Assert.Single(connections);

	public IVoiceConnection Create()
	{
		var connection = new FakeVoiceConnection
		{
			ConnectsAtOnce = ConnectsAtOnce,
			ServerGroups = ServerGroups,
			OnlineUsers = OnlineUsers,
		};
		ImmutableInterlocked.Update(ref connections, all => all.Add(connection));
		return connection;
	}
}

/// <summary>The test decides what happens to every attempt to connect.</summary>
internal sealed class FakeVoiceConnection : IVoiceConnection
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

	private readonly Channel<FakeConnectAttempt> attempts = Channel.CreateUnbounded<FakeConnectAttempt>();
	private readonly TaskCompletionSource disconnectHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Channel<bool> departures = Channel.CreateUnbounded<bool>();

	private readonly Channel<SentChat> chats = Channel.CreateUnbounded<SentChat>();
	private readonly Channel<string> descriptions = Channel.CreateUnbounded<string>();
	private ImmutableList<SentChat> sentChats = [];
	private ImmutableList<string> joined = [];

	public event Action<ConnectionEvent>? ConnectionChanged;

	public event Action<ChatMessage>? MessageReceived;

	public FakeAudioPlayback FakeAudio { get; } = new();

	public IAudioPlayback Audio => FakeAudio;

	public bool IsConnected { get; private set; }

	/// <inheritdoc cref="FakeVoice.ConnectsAtOnce"/>
	public bool ConnectsAtOnce { get; init; }

	/// <summary>What the bot connected with last; <c>null</c> before it tried.</summary>
	public ConnectionSettings? Settings { get; private set; }

	/// <summary>Every chat message the bot sent so far, in order.</summary>
	public IReadOnlyList<SentChat> SentChats => sentChats;

	/// <summary>Whether an attempt to connect was started that the test did not take yet.</summary>
	public bool HasNextAttempt => attempts.Reader.TryPeek(out _);

	/// <summary>While set, leaving the server takes until this is completed.</summary>
	public TaskCompletionSource? HoldDisconnect { get; set; }

	/// <summary>Completes when leaving the server is held up.</summary>
	public Task DisconnectHeld => disconnectHeld.Task.WaitAsync(TestContext.Current.CancellationToken);

	/// <summary>While set, connecting blocks its caller, which a real connection must not do.</summary>
	public ManualResetEventSlim? BlockConnect { get; set; }

	/// <summary>The next attempt to connect, as soon as there is one.</summary>
	public async Task<FakeConnectAttempt> NextAttempt() =>
		await attempts.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience);

	/// <summary>Completes when the bot has left the server after it was told to.</summary>
	public async Task Left() =>
		await departures.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience);

	public void Lose(string reason, ConnectionFailure failure = ConnectionFailure.Transient)
	{
		IsConnected = false;
		ConnectionChanged?.Invoke(new ConnectionEvent.Lost(failure, reason));
	}

	/// <summary>A TeamSpeak user writes to the bot privately or into its channel.</summary>
	public void Say(string text, ChatSender? sender = null, bool isPrivate = false) =>
		MessageReceived?.Invoke(new ChatMessage(sender ?? Alice, isPrivate, text));

	/// <summary>A user in the channel of the bot.</summary>
	public static ChatSender Alice { get; } = new("7", "alice-unique-id=", "Alice") { InChannelOfBot = true };

	/// <summary>The next chat message the bot sent.</summary>
	public async Task<SentChat> NextChat() =>
		await chats.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience);

	/// <summary>The next description the bot set.</summary>
	public async Task<string> NextDescription() =>
		await descriptions.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Patience);

	/// <summary>Raises an event that no bot can handle, which makes the bot crash.</summary>
	public void Crash() => ConnectionChanged?.Invoke(null!);

	/// <summary>Someone moves the bot to another channel.</summary>
	public void Move(string channel) => ConnectionChanged?.Invoke(new ConnectionEvent.Moved(channel));

	public async Task<string?> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken)
	{
		Settings = settings;
		var attempt = new FakeConnectAttempt(settings, cancellationToken);
		if (ConnectsAtOnce)
			attempt.Succeed();
		attempts.Writer.TryWrite(attempt);
		BlockConnect?.Wait(CancellationToken.None);
		var channelProblem = await attempt.Result;
		IsConnected = true;
		return channelProblem;
	}

	public async Task DisconnectAsync(CancellationToken cancellationToken)
	{
		if (HoldDisconnect is { } hold)
		{
			var held = hold.Task.WaitAsync(cancellationToken);
			disconnectHeld.TrySetResult();
			await held.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		}
		IsConnected = false;
		departures.Writer.TryWrite(true);
	}

	public Task SendChatAsync(ChatTarget target, string text, CancellationToken cancellationToken)
	{
		var chat = new SentChat(target, text);
		ImmutableInterlocked.Update(ref sentChats, all => all.Add(chat));
		chats.Writer.TryWrite(chat);
		return Task.CompletedTask;
	}

	public TimeSpan? Ping { get; set; }

	/// <summary>The server groups the voice server has.</summary>
	public IReadOnlyList<ServerGroup> ServerGroups { get; set; } = [];

	public Task<IReadOnlyList<ServerGroup>> ServerGroupsAsync(CancellationToken cancellationToken) =>
		Task.FromResult(IsConnected ? ServerGroups : []);

	/// <summary>The users on the voice server besides the bot.</summary>
	public IReadOnlyList<VoiceUser> OnlineUsers { get; set; } = [];

	public Task<IReadOnlyList<VoiceUser>> OnlineUsersAsync(CancellationToken cancellationToken) =>
		Task.FromResult(IsConnected ? OnlineUsers : []);

	/// <summary>Where the bot went on its own, in order: "user 7" or the channel, "" for the default channel.</summary>
	public IReadOnlyList<string> Joined => joined;

	/// <summary>While set, the voice server does not let the bot into any channel, for this reason.</summary>
	public string? JoinProblem { get; set; }

	public Task JoinUserAsync(string clientId, CancellationToken cancellationToken) => Join($"user {clientId}");

	public Task JoinChannelAsync(string? channel, Secret? password, CancellationToken cancellationToken) => Join(channel ?? "");

	private Task Join(string where)
	{
		if (JoinProblem is { } problem)
			return Task.FromException(new VoiceConnectionException(problem));
		ImmutableInterlocked.Update(ref joined, all => all.Add(where));
		return Task.CompletedTask;
	}

	public Task SetDescriptionAsync(string text, CancellationToken cancellationToken)
	{
		descriptions.Writer.TryWrite(text);
		return Task.CompletedTask;
	}
}

internal sealed record SentChat(ChatTarget Target, string Text);

internal sealed class FakeConnectAttempt(ConnectionSettings settings, CancellationToken cancellation)
{
	private readonly TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public ConnectionSettings Settings => settings;

	public Task<string?> Result => result.Task.WaitAsync(cancellation);

	/// <param name="channelProblem">Why the bot is not in the channel of the settings.</param>
	public void Succeed(string? channelProblem = null) => result.TrySetResult(channelProblem);

	public void Fail(Exception exception) => result.TrySetException(exception);
}
