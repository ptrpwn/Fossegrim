using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Server.Api;

namespace Fossegrim.Server.Events;

/// <summary>Hands the events of the bots to every open web page, as server-sent events.</summary>
internal sealed class EventStream(TimeProvider time, IHostApplicationLifetime lifetime) : IBotEventSink
{
	/// <summary>How long nothing is sent at most, and how often a login is checked again.</summary>
	public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

	/// <summary>A page that is so many events behind is cut off. It connects again and gets a new snapshot.</summary>
	private const int MaxWaiting = 1000;

	/// <summary>The open pages, with whether they see the settings of the bots.</summary>
	private readonly ConcurrentDictionary<Channel<SseItem<string>>, bool> open = new();

	public void Publish(BotEvent change)
	{
		switch (change)
		{
		case BotEvent.StateChanged(var state):
			Send(EventNames.Bot, state.ToEvent());
			break;
		case BotEvent.PlaylistChanged(var bot, var version, var queue, var played):
			Send(EventNames.Playlist, new PlaylistChanged(bot, version, queue.ToContract(), played.ToContract()));
			break;
		case BotEvent.NowPlayingChanged(var bot, var version, var player):
			Send(EventNames.Player, new NowPlayingChanged(bot, version, player.ToContract()));
			break;
		case BotEvent.PositionChanged(var bot, var version, var item, var position):
			Send(EventNames.Position, new PlayerPositionChanged(bot, version, item, position));
			break;
		case BotEvent.TrackSkipped(var bot, _, var item, var failure):
			var name = item.Track?.Title ?? item.Link;
			Notify(failure.ToNotification(NotificationKind.TrackSkipped, bot, name, NotificationTexts.TrackSkipped(name, failure.Detail)));
			break;
		case BotEvent.PlaybackStopped(var bot, _, var failure):
			Notify(failure.ToNotification(NotificationKind.PlaybackStopped, bot, null, NotificationTexts.PlaybackStopped(failure.Detail)));
			break;
		case BotEvent.NotResolved(var bot, _, var item, var failure):
			Notify(failure.ToNotification(NotificationKind.NotFound, bot, item.Link, NotificationTexts.NotFound(item.Link, failure.Detail)));
			break;
		case BotEvent.SettingsChanged(var bot, var version, var configuration):
			Send(EventNames.Settings,
				new BotSettingsChanged(bot, version, configuration.ToContract(), configuration.Roles.ToContract()), onlyWithSettings: true);
			break;
		case BotEvent.Deleted(var bot, _):
			Send(EventNames.Deleted, new BotDeleted(bot));
			break;
		default:
			throw new ArgumentOutOfRangeException(nameof(change), change, null);
		}
	}

	public void Notify(Notification notification) => Send(EventNames.Notification, notification);

	/// <param name="snapshot">All bots as they are now. Asked after the page is told of every change, so that none is missed.</param>
	/// <param name="isSignedIn">Whether the login that opened the page still counts.</param>
	/// <param name="seesSettings">Whether the page gets the settings of the bots as well, which only the admin may see.</param>
	public async IAsyncEnumerable<SseItem<string>> Follow(Func<IEnumerable<Contracts.BotState>> snapshot, Func<bool> isSignedIn, bool seesSettings,
		[EnumeratorCancellation] CancellationToken cancellationToken)
	{
		using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.ApplicationStopping);
		var events = Channel.CreateBounded<SseItem<string>>(MaxWaiting);
		open[events] = seesSettings;
		try
		{
			yield return Event(EventNames.Snapshot, snapshot().ToList());
			var checkedAt = time.GetTimestamp();
			while (true)
			{
				var (item, hasEnded) = await Next(events.Reader, ending.Token);
				if (time.GetElapsedTime(checkedAt) >= KeepAlive)
				{
					checkedAt = time.GetTimestamp();
					hasEnded |= !isSignedIn();
				}
				if (hasEnded)
					yield break;
				yield return item ?? new SseItem<string>("{}", EventNames.KeepAlive);
			}
		}
		finally
		{
			open.TryRemove(events, out _);
		}
	}

	/// <returns>The next event, or none when nothing came for so long that the page should hear something.</returns>
	private async Task<(SseItem<string>? Item, bool HasEnded)> Next(ChannelReader<SseItem<string>> events, CancellationToken ending)
	{
		using var quiet = new CancellationTokenSource(KeepAlive, time);
		using var either = CancellationTokenSource.CreateLinkedTokenSource(ending, quiet.Token);
		try
		{
			return (await events.ReadAsync(either.Token), false);
		}
		catch (OperationCanceledException)
		{
			return (null, ending.IsCancellationRequested);
		}
		catch (ChannelClosedException)
		{
			return (null, true);
		}
	}

	private void Send<T>(string name, T content, bool onlyWithSettings = false)
	{
		if (open.IsEmpty)
			return;
		// Written once for all pages.
		var item = Event(name, content);
		foreach (var (events, seesSettings) in open)
			if ((seesSettings || !onlyWithSettings) && !events.Writer.TryWrite(item))
				events.Writer.TryComplete();
	}

	private static SseItem<string> Event<T>(string name, T content) =>
		new(JsonSerializer.Serialize(content, JsonSerializerOptions.Web), name);
}
