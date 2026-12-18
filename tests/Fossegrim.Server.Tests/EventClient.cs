using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Text.Json;
using System.Threading.Channels;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>An open web page as the server sees it: follows the events of a server.</summary>
internal sealed class EventClient : IAsyncDisposable
{
	public const string Path = "/api/v1/events";

	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

	private static readonly IReadOnlyDictionary<string, Type> Types = new Dictionary<string, Type>
	{
		[EventNames.Snapshot] = typeof(BotState[]),
		[EventNames.Bot] = typeof(BotStateChanged),
		[EventNames.Playlist] = typeof(PlaylistChanged),
		[EventNames.Player] = typeof(NowPlayingChanged),
		[EventNames.Position] = typeof(PlayerPositionChanged),
		[EventNames.Settings] = typeof(BotSettingsChanged),
		[EventNames.Deleted] = typeof(BotDeleted),
		[EventNames.Notification] = typeof(Notification),
	};

	private readonly HttpResponseMessage response;
	private readonly CancellationTokenSource leaving = new();
	private readonly Channel<object> events = Channel.CreateUnbounded<object>();
	private readonly ConcurrentQueue<string> raw = new();
	private readonly Task reading;
	private int keptAlive;

	private EventClient(HttpResponseMessage response)
	{
		this.response = response;
		reading = Read();
	}

	/// <summary>Returns once the server tells this page of every change.</summary>
	public static Task<EventClient> Connect(InMemoryServer server) => Connect(server.CreateSignedInClient());

	/// <inheritdoc cref="Connect(InMemoryServer)"/>
	public static async Task<EventClient> Connect(HttpClient http)
	{
		var response = await http.GetAsync(Path, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
		response.EnsureSuccessStatusCode();
		Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
		var client = new EventClient(response);
		client.Snapshot = await client.Next<BotState[]>();
		return client;
	}

	/// <summary>What the first event said.</summary>
	public IReadOnlyList<BotState> Snapshot { get; private set; } = [];

	/// <summary>Completes when the server has closed the connection.</summary>
	public Task Closed => reading.WaitAsync(Patience, TestContext.Current.CancellationToken);

	/// <summary>Every event received so far as it came over the wire.</summary>
	public IEnumerable<string> Raw => raw;

	/// <summary>How often the server only said that it is still there.</summary>
	public int KeptAlive => keptAlive;

	/// <summary>The next event of any kind, which must be a <typeparamref name="T"/>.</summary>
	public async Task<T> Next<T>()
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(Patience);
		return Assert.IsType<T>(await events.Reader.ReadAsync(patience.Token));
	}

	/// <summary>The next event of type <typeparamref name="T"/>; events of other types before it are skipped.</summary>
	public async Task<T> NextOf<T>()
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(Patience);
		while (true)
			if (await events.Reader.ReadAsync(patience.Token) is T found)
				return found;
	}

	public async ValueTask DisposeAsync()
	{
		await leaving.CancelAsync();
		response.Dispose();
		await reading;
		leaving.Dispose();
	}

	private async Task Read()
	{
		await Task.Yield();
		try
		{
			await using var stream = await response.Content.ReadAsStreamAsync(leaving.Token);
			await foreach (var item in SseParser.Create(stream).EnumerateAsync(leaving.Token))
			{
				if (item.EventType == EventNames.KeepAlive)
				{
					Interlocked.Increment(ref keptAlive);
					continue;
				}
				raw.Enqueue(item.Data);
				events.Writer.TryWrite(JsonSerializer.Deserialize(item.Data, Types[item.EventType], JsonSerializerOptions.Web)!);
			}
		}
		catch (Exception) when (leaving.IsCancellationRequested)
		{
		}
		catch (Exception e) when (e is IOException or HttpRequestException)
		{
			// The server is gone.
		}
	}
}
