using System.Net;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using Microsoft.Extensions.Logging;
using TSLib;
using TSLib.Full;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Fossegrim.TeamSpeak;

/// <summary>Connects one bot to TeamSpeak servers. Every connection is a session of its own.</summary>
internal sealed partial class TeamSpeakConnection(ILogger<TeamSpeakConnection> logger, TimeProvider time) : IVoiceConnection
{
	/// <summary>How long a server may take to let go of a connection that was given up before it was established.</summary>
	private static readonly TimeSpan AbandonTimeout = TimeSpan.FromSeconds(2);

	private readonly TeamSpeakPlayback playback = new();

	// Set and cleared by connect and disconnect; read by chat as well.
	private volatile TeamSpeakSession? session;

	// The connection on which a refused description was logged, so that it is logged once per connection only: a
	// server that refuses it does so for every track.
	private TeamSpeakSession? descriptionRefusedOn;

	public event Action<ConnectionEvent>? ConnectionChanged;

	public event Action<ChatMessage>? MessageReceived;

	public IAudioPlayback Audio => playback;

	public TimeSpan? Ping => session?.Ping;

	public async Task SendChatAsync(ChatTarget target, string text, CancellationToken cancellationToken)
	{
		if (session is not { } open)
			return;
		try
		{
			await open.SendChatAsync(target, ChatText.Cut(text, ChatText.MaxMessageLength)).WaitAsync(cancellationToken);
		}
		catch (VoiceConnectionException e)
		{
			LogChatNotSent(e.Message);
			throw;
		}
	}

	public async Task SetDescriptionAsync(string text, CancellationToken cancellationToken)
	{
		if (session is not { } open)
			return;
		try
		{
			await open.SetDescriptionAsync(ChatText.Cut(text, ChatText.MaxDescriptionLength)).WaitAsync(cancellationToken);
		}
		catch (VoiceConnectionException e)
		{
			// Usually a missing permission on the server, which does not keep the bot from playing.
			if (Interlocked.Exchange(ref descriptionRefusedOn, open) != open)
				LogDescriptionNotSet(e.Message);
			throw;
		}
	}

	public async Task JoinUserAsync(string clientId, CancellationToken cancellationToken)
	{
		if (session is { } open)
			await open.JoinUserAsync(clientId).WaitAsync(cancellationToken);
	}

	public async Task JoinChannelAsync(string? channel, Secret? password, CancellationToken cancellationToken)
	{
		if (session is { } open)
			await open.JoinChannelAsync(channel, password?.Reveal()).WaitAsync(cancellationToken);
	}

	public async Task<IReadOnlyList<ServerGroup>> ServerGroupsAsync(CancellationToken cancellationToken) =>
		session is { } open ? await open.ServerGroupsAsync().WaitAsync(cancellationToken) : [];

	public async Task<IReadOnlyList<VoiceUser>> OnlineUsersAsync(CancellationToken cancellationToken) =>
		session is { } open ? await open.OnlineUsersAsync().WaitAsync(cancellationToken) : [];

	public async Task<string?> ConnectAsync(ConnectionSettings settings, CancellationToken cancellationToken)
	{
		if (session is not null)
			throw new InvalidOperationException("The last connection was not closed.");

		var identity = TeamSpeakIdentities.Read(settings.Identity)
			?? throw new VoiceConnectionException("The identity of the bot is damaged.", ConnectionFailure.InvalidIdentity);
		var address = await ResolveAsync(settings.ServerAddress, cancellationToken)
			?? throw new VoiceConnectionException("The server address could not be found.");

		var opened = new TeamSpeakSession(OnChanged, message => MessageReceived?.Invoke(message));
		try
		{
			var channelProblem = await opened.ConnectAsync(
				new ConnectionDataFull(
					address.ToString(),
					identity,
					username: settings.Nickname,
					serverPassword: ToPassword(settings.ServerPassword),
					defaultChannel: settings.LastChannel ?? settings.Channel,
					defaultChannelPassword: ToPassword(settings.ChannelPassword)),
				settings.Channel,
				settings.ChannelPassword?.Reveal(),
				settings.LastChannel,
				cancellationToken);
			session = opened;
			playback.Target = opened.SendVoice;
			LogConnected(settings.Nickname, address);
			if (channelProblem is not null)
				LogNotInChannel(channelProblem);
			return channelProblem;
		}
		catch
		{
			using var timeout = new CancellationTokenSource(AbandonTimeout, time);
			await opened.CloseAsync(timeout.Token);
			throw;
		}
	}

	public async Task DisconnectAsync(CancellationToken cancellationToken)
	{
		if (session is not { } open)
			return;
		session = null;
		playback.Target = null;
		await open.CloseAsync(cancellationToken);
	}

	// Comes on the thread of the session.
	private void OnChanged(ConnectionEvent change)
	{
		switch (change)
		{
		case ConnectionEvent.Lost(var failure, var reason):
			LogLost(failure, reason);
			break;
		case ConnectionEvent.Moved(var channel):
			LogMoved(channel);
			break;
		}
		ConnectionChanged?.Invoke(change);
	}

	/// <summary>
	/// TSLib would resolve the address itself, but it cannot be cancelled meanwhile and remembers failures for minutes.
	/// </summary>
	private async Task<IPEndPoint?> ResolveAsync(string address, CancellationToken cancellationToken)
	{
		try
		{
			return await TsDnsResolver.TryResolveUncached(address).WaitAsync(cancellationToken);
		}
		catch (Exception e) when (e is not OperationCanceledException)
		{
			LogResolveFailed(e);
			return null;
		}
	}

	private static Password ToPassword(Secret? secret) =>
		secret is null ? Password.Empty : Password.FromPlain(secret.Reveal());

	[LoggerMessage(LogLevel.Information, "{Nickname} is connected to {Address}")]
	private partial void LogConnected(string nickname, IPEndPoint address);

	[LoggerMessage(LogLevel.Warning, "Not in the channel of the settings: {Problem}")]
	private partial void LogNotInChannel(string problem);

	[LoggerMessage(LogLevel.Warning, "Connection lost ({Failure}): {Reason}")]
	private partial void LogLost(ConnectionFailure failure, string reason);

	[LoggerMessage(LogLevel.Information, "Moved to channel {Channel}")]
	private partial void LogMoved(string channel);

	[LoggerMessage(LogLevel.Warning, "A chat message could not be sent: {Reason}")]
	private partial void LogChatNotSent(string reason);

	[LoggerMessage(LogLevel.Warning, "The description could not be set, and is not reported again on this connection: {Reason}")]
	private partial void LogDescriptionNotSet(string reason);

	[LoggerMessage(LogLevel.Warning, "The server address could not be resolved")]
	private partial void LogResolveFailed(Exception exception);
}
