using System.Collections.Immutable;
using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;

namespace Fossegrim.Core.Bots;

/// <summary>Creates the bots, runs them until the server stops, and starts a bot again when it crashes.</summary>
public sealed class BotManager(
	IBotStore store,
	IBotSecretStore secretStore,
	IVoiceConnectionFactory voiceConnections,
	IBotEventSink events,
	IBotErrorReport errors,
	MediaSources media,
	IAudioSourceFactory audioSources,
	IChatTexts texts,
	IServerSettingsStore settings,
	TimeProvider time)
{
	private const int CrashLimit = 5;
	private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(5);

	private readonly BotDependencies dependencies = new(events, errors, media, audioSources, texts, settings, time);

	private ImmutableList<Bot> bots = [];

	// The supervising loop of every bot that runs or is being deleted.
	private ImmutableDictionary<Bot, Task> loops = ImmutableDictionary<Bot, Task>.Empty;

	/// <summary>Every chat message to any of the bots, with the ID of the bot. Raised on any thread.</summary>
	public event Action<Guid, ChatMessage>? ChatMessageReceived;

	/// <summary>Oldest first.</summary>
	internal IReadOnlyList<Bot> All => bots;

	/// <summary>Brings back the bots of earlier runs. Called once, before anything else.</summary>
	public void Start()
	{
		foreach (var (id, settings, runtime, playlist, history, roles) in store.LoadAll())
			Add(id, new BotConfiguration(settings, secretStore.Load(id), roles), runtime, playlist, history);
	}

	/// <summary>Takes all bots off their servers.</summary>
	public async Task StopAsync(CancellationToken cancellationToken)
	{
		await Task.WhenAll(bots.Select(bot => bot.Stop()));
		await Task.WhenAll(loops.Values).WaitAsync(cancellationToken);
	}

	internal Bot? Find(Guid id) => bots.Find(bot => bot.Id == id);

	/// <summary>
	/// Makes the bot leave its server and stop, and waits for that. Afterwards nothing is kept of it.
	/// </summary>
	/// <returns>Whether the bot was there to delete; not when someone else deleted it meanwhile.</returns>
	internal async Task<bool> Delete(Bot bot)
	{
		var found = false;
		ImmutableInterlocked.Update(ref bots, all =>
		{
			found = all.Contains(bot);
			return all.Remove(bot);
		});
		if (!found)
			return false;
		await bot.Stop();
		await loops[bot];
		ImmutableInterlocked.Update(ref loops, all => all.Remove(bot));
		// Once the bot is gone from the store, a restart of the server cannot bring it back, whatever is left of it.
		store.Remove(bot.Id);
		secretStore.Remove(bot.Id);
		events.Publish(new BotEvent.Deleted(bot.Id, bot.State.Version + 1));
		return true;
	}

	internal Bot Create(BotConfiguration configuration)
	{
		var id = Guid.NewGuid();
		secretStore.Save(id, configuration.Secrets);
		store.Add(new StoredBot(id, configuration.Settings, BotRuntime.Stopped, StoredPlaylist.Empty, [], configuration.Roles), time.GetUtcNow());
		return Add(id, configuration, BotRuntime.Stopped, StoredPlaylist.Empty, []);
	}

	private Bot Add(Guid id, BotConfiguration configuration, BotRuntime runtime, StoredPlaylist playlist,
		IReadOnlyList<HistoryEntry> history)
	{
		var bot = new Bot(
			id,
			configuration,
			runtime,
			playlist,
			history,
			new Storage(id, store, secretStore, errors),
			voiceConnections.Create(),
			dependencies,
			(botId, message) => ChatMessageReceived?.Invoke(botId, message));
		// Its loop is known before anyone can find the bot to delete it.
		var loop = Task.Run(() => Supervise(bot));
		ImmutableInterlocked.Update(ref loops, all => all.Add(bot, loop));
		ImmutableInterlocked.Update(ref bots, all => all.Add(bot));
		return bot;
	}

	/// <summary>Runs the bot and starts it again after a crash. A bot that crashes too often fails instead.</summary>
	private async Task Supervise(Bot bot)
	{
		var crashes = new Queue<DateTimeOffset>();
		string? failure = null;
		while (true)
		{
			try
			{
				await bot.RunAsync(failure);
				return;
			}
			catch (Exception e)
			{
				errors.Crashed(bot.Id, e);
				var now = time.GetUtcNow();
				crashes.Enqueue(now);
				while (now - crashes.Peek() >= CrashWindow)
					crashes.Dequeue();
				failure = null;
				if (crashes.Count >= CrashLimit)
				{
					// Once someone connects the failed bot again, it may crash as often as a new one.
					crashes.Clear();
					failure = $"The bot crashed {CrashLimit} times in {CrashWindow.TotalMinutes:0} minutes.";
				}
			}
		}
	}

	/// <summary>Keeps what one bot has to keep in the stores of all bots.</summary>
	private sealed class Storage(Guid id, IBotStore store, IBotSecretStore secretStore, IBotErrorReport errors) : IBotStorage
	{
		public void SaveConfiguration(BotConfiguration configuration)
		{
			secretStore.Save(id, configuration.Secrets);
			store.SaveSettings(id, configuration.Settings, configuration.Roles);
		}

		public void SaveRuntime(BotRuntime runtime)
		{
			try
			{
				store.SaveRuntime(id, runtime);
			}
			catch (Exception e)
			{
				errors.RuntimeNotStored(id, e);
			}
		}

		public void SavePlaylist(StoredPlaylist playlist)
		{
			try
			{
				store.SavePlaylist(id, playlist);
			}
			catch (Exception e)
			{
				errors.QueueNotStored(id, e);
			}
		}

		public void AddToHistory(HistoryEntry entry)
		{
			try
			{
				store.AddToHistory(id, entry);
			}
			catch (Exception e)
			{
				errors.HistoryNotStored(id, e);
			}
		}
	}
}
