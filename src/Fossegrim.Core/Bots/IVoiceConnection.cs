using Fossegrim.Core.Media;

namespace Fossegrim.Core.Bots;

/// <summary>Port: creates the voice connection of a new bot.</summary>
public interface IVoiceConnectionFactory
{
	IVoiceConnection Create();
}

/// <summary>
/// Port: the connection of one bot to a voice server. It connects and disconnects for one caller at a time and can connect
/// again and again; chat and description may be sent meanwhile. No method blocks its caller.
/// </summary>
public interface IVoiceConnection
{
	/// <summary>
	/// Something happened to the connection that nobody asked for. Raised on any thread,
	/// but not before <see cref="ConnectAsync"/> was called and not after <see cref="DisconnectAsync"/> has completed.
	/// </summary>
	event Action<ConnectionEvent> ConnectionChanged;

	/// <summary>Someone else wrote to the bot or into its channel. Raised on any thread while connected.</summary>
	event Action<ChatMessage> MessageReceived;

	/// <summary>Sends what the bot plays, whether connected or not. The same for every connection.</summary>
	IAudioPlayback Audio { get; }

	/// <summary>How long the voice server took to answer last; <c>null</c> while that is not known.</summary>
	TimeSpan? Ping { get; }

	/// <summary>
	/// Completes when the bot is on the server: in the last channel of the settings if it still can be joined, else in
	/// their channel if it can be joined, else in the default channel. When it throws, nothing is left of the connection.
	/// </summary>
	/// <returns>Why the bot is not in the channel of the settings; <c>null</c> when it is, or when it is in the last one.</returns>
	/// <exception cref="VoiceConnectionException">The connection could not be established.</exception>
	Task<string?> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken);

	/// <summary>
	/// Leaves the server, if connected. Once it has completed, nothing is left of the connection;
	/// cancelling only means not to wait for the server any longer.
	/// </summary>
	Task DisconnectAsync(CancellationToken cancellationToken);

	/// <summary>Sends a chat message, cut to what the server takes. Does nothing while not connected.</summary>
	/// <exception cref="VoiceConnectionException">The server did not take it.</exception>
	Task SendChatAsync(ChatTarget target, string text, CancellationToken cancellationToken);

	/// <summary>Sets what others see as the description of the bot, cut to what the server takes. Does nothing while not connected.</summary>
	/// <exception cref="VoiceConnectionException">The server did not take it, for example for a missing permission.</exception>
	Task SetDescriptionAsync(string text, CancellationToken cancellationToken);

	/// <summary>Goes to the channel a user is in. Does nothing while not connected.</summary>
	/// <param name="clientId">See <see cref="ChatSender.ClientId"/>.</param>
	/// <exception cref="VoiceConnectionException">The user is not there any more, or the server does not let the bot in.</exception>
	Task JoinUserAsync(string clientId, CancellationToken cancellationToken);

	/// <summary>Goes to a channel. Does nothing while not connected.</summary>
	/// <param name="channel">Path or ID of the channel; <c>null</c> for the default channel of the server.</param>
	/// <exception cref="VoiceConnectionException">There is no such channel, or the server does not let the bot in.</exception>
	Task JoinChannelAsync(string? channel, Secret? password, CancellationToken cancellationToken);

	/// <summary>The server groups that users of the voice server can be in, as far as it told; empty while not connected.</summary>
	Task<IReadOnlyList<ServerGroup>> ServerGroupsAsync(CancellationToken cancellationToken);

	/// <summary>
	/// The users on the voice server, as far as it told: each identity once, without the bot and without server queries.
	/// Empty while not connected.
	/// </summary>
	Task<IReadOnlyList<VoiceUser>> OnlineUsersAsync(CancellationToken cancellationToken);
}

/// <summary>A user on the voice server.</summary>
/// <param name="UniqueId">As <see cref="ChatSender.UniqueId"/> names it.</param>
public sealed record VoiceUser(string UniqueId, string Nickname);

/// <summary>A group on the voice server that its admins put users in.</summary>
/// <param name="Id">As <see cref="ChatSender.ServerGroups"/> names it.</param>
public sealed record ServerGroup(string Id, string Name);

/// <summary>A chat message to the bot.</summary>
/// <param name="IsPrivate">Whether it was written to the bot only; otherwise into the channel of the bot.</param>
public sealed record ChatMessage(ChatSender Sender, bool IsPrivate, string Text)
{
	/// <summary>Where an answer goes that everyone who saw the message may see.</summary>
	public ChatTarget Origin => IsPrivate ? Sender.Private : ChatTarget.Channel.Instance;
}

/// <summary>Who wrote a chat message.</summary>
/// <param name="ClientId">The connection of the user on the voice server, to answer privately. Changes when the user connects again.</param>
/// <param name="UniqueId">Stays the same for the identity of the user; cannot be faked.</param>
public sealed record ChatSender(string ClientId, string UniqueId, string Nickname)
{
	/// <summary>The server groups the user is in, by ID; empty when the voice server did not say.</summary>
	public IReadOnlyList<string> ServerGroups { get; init; } = [];

	/// <summary>Whether the user was in the channel of the bot when writing; <c>false</c> when the voice server did not say.</summary>
	public bool InChannelOfBot { get; init; }

	public ChatTarget Private => new ChatTarget.User(ClientId);
}

public abstract record ChatTarget
{
	private ChatTarget() { }

	/// <summary>The channel the bot is in.</summary>
	public sealed record Channel : ChatTarget
	{
		public static Channel Instance { get; } = new();
	}

	/// <summary>One user, privately.</summary>
	public sealed record User(string ClientId) : ChatTarget;
}

/// <param name="Channel">Path or ID of the channel to join; <c>null</c> for the default channel of the server.</param>
/// <param name="LastChannel">
/// The channel someone moved the bot to before it lost the connection, as the voice connection reported it.
/// Joined instead of <paramref name="Channel"/> while it exists, so that the bot does not leave it on its own.
/// </param>
public sealed record ConnectionSettings(
	string ServerAddress,
	string Nickname,
	string? Channel,
	Secret Identity,
	Secret? ServerPassword,
	Secret? ChannelPassword,
	string? LastChannel = null);

public abstract record ConnectionEvent
{
	private ConnectionEvent() { }

	/// <summary>The connection is gone.</summary>
	public sealed record Lost(ConnectionFailure Failure, string Reason) : ConnectionEvent;

	/// <summary>Someone moved the bot to another channel, or kicked it out of its channel.</summary>
	/// <param name="Channel">The channel the bot is in now, in a form the settings of a connection take.</param>
	public sealed record Moved(string Channel) : ConnectionEvent;
}

/// <summary>Why a connection could not be established or ended.</summary>
public enum ConnectionFailure
{
	/// <summary>Trying again later may help: the server cannot be reached, restarts, is full, and so on.</summary>
	Transient,
	WrongServerPassword,
	Banned,
	SecurityLevelTooLow,
	KickedFromServer,

	/// <summary>The identity of the bot is missing or cannot be used.</summary>
	InvalidIdentity,
}

/// <summary>A connection could not be established. The message says why and contains no secrets.</summary>
public sealed class VoiceConnectionException(string message, ConnectionFailure failure = ConnectionFailure.Transient)
	: Exception(message)
{
	public ConnectionFailure Failure { get; } = failure;
}
