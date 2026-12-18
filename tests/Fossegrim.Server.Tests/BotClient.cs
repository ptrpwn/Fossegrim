using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>One bot as a client of the API sees it.</summary>
/// <param name="events">What the bot publishes on the server the client talks to; <c>null</c> for a server in another process.</param>
internal sealed class BotClient(HttpClient client, Guid id, ObservedBotEvents? events)
{
	public Guid Id => id;

	public string Path => $"/api/v1/bots/{id}";

	/// <summary>Creates a bot on the server of the client and returns it.</summary>
	public static Task<BotClient> Create(InMemoryServer server, HttpClient owner, object settings) =>
		Create(owner, settings, server.BotEvents);

	/// <summary>Creates a bot on a server in another process and returns it.</summary>
	public static Task<BotClient> Create(HttpClient owner, object settings) => Create(owner, settings, null);

	/// <summary>The same bot on another server that uses the same data directory.</summary>
	public BotClient On(InMemoryServer server) => new(server.CreateSignedInClient(), id, server.BotEvents);

	public Task<BotState> State() => client.Get<BotState>($"{Path}/state");

	public Task<HttpResponseMessage> Connect() => client.Post($"{Path}/connect");

	public Task<HttpResponseMessage> Disconnect() => client.Post($"{Path}/disconnect");

	public Task<HttpResponseMessage> Delete() => client.Delete(Path);

	/// <summary>Waits until the server no longer lists the bot.</summary>
	public Task Gone() => Eventually.Until(async () => (await client.Get<BotSummary[]>("/api/v1/bots")).All(bot => bot.Id != id));

	public Task<HttpResponseMessage> Put(string path, object body) => client.Put($"{Path}/{path}", body);

	/// <summary>Sends the body as it is, also when it is no valid request.</summary>
	public Task<HttpResponseMessage> PutJson(string path, string body) => client.PutAsync($"{Path}/{path}",
		new StringContent(body, System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

	public Task<HttpResponseMessage> Get(string path) => client.GetAsync($"{Path}/{path}", TestContext.Current.CancellationToken);

	public Task<ChatRoles> Roles() => client.Get<ChatRoles>($"{Path}/roles");

	/// <summary>Sets who may control the bot in chat; what is left out is as at first.</summary>
	public async Task SetRoles(string mode = "everyone", string[]? djGroups = null, string[]? djUsers = null,
		bool channelOnly = true, bool listenersMayPlay = true)
	{
		using var response = await Put("roles", new { mode, djGroups, djUsers, channelOnly, listenersMayPlay });
		response.EnsureSuccessStatusCode();
	}

	/// <summary>Adds at the end of the queue, unless told otherwise.</summary>
	public Task<HttpResponseMessage> Enqueue(string query, string? placement = null) =>
		client.Post($"{Path}/queue", placement is null ? new { query } : new { query, placement });

	/// <summary>Sends a request without a body to a path of the bot.</summary>
	public Task<HttpResponseMessage> Post(string path) => client.Post($"{Path}/{path}");

	public Task<HttpResponseMessage> DeletePath(string path) => client.Delete($"{Path}/{path}");

	public Task<IReadOnlyList<QueueItem>> Queue() => client.Get<IReadOnlyList<QueueItem>>($"{Path}/queue");

	public Task<IReadOnlyList<HistoryEntry>> History() => client.Get<IReadOnlyList<HistoryEntry>>($"{Path}/history");

	public Task<HttpResponseMessage> Remove(Guid item) => client.Delete($"{Path}/queue/{item}");

	/// <param name="mode">off, one or all.</param>
	public Task<HttpResponseMessage> Repeat(string mode) => client.Put($"{Path}/player/repeat", new { mode });

	public Task<HttpResponseMessage> Volume(object volume) => client.Put($"{Path}/player/volume", new { volume });

	/// <summary>Play, pause, resume, skip or stop.</summary>
	public Task<HttpResponseMessage> Player(string action, object? body = null) => client.Post($"{Path}/player/{action}", body);

	/// <summary>Waits until the player is in this state.</summary>
	public Task<BotState> Plays(PlayerState expected) =>
		Has(state => state.Player.State == expected, $"with a player that is {expected}");

	/// <summary>Waits until the bot has reacted to something that happened outside of the API.</summary>
	public Task<BotState> Reaches(ConnectionState expected) =>
		Has(state => state.Connection.State == expected, $"in state {expected}");

	/// <inheritdoc cref="Reaches"/>
	public async Task<BotState> Has(Func<BotState, bool> condition, string description = "as expected")
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(Eventually.Patience);
		while (true)
		{
			var state = await State();
			if (condition(state))
				return state;
			try
			{
				await NextChange(state, patience.Token);
			}
			catch (OperationCanceledException) when (patience.IsCancellationRequested)
			{
				Assert.Fail($"The bot is {state.Connection} with {state.Player} and {state.Queue.Count} queued instead of {description}");
			}
		}
	}

	private static async Task<BotClient> Create(HttpClient owner, object settings, ObservedBotEvents? events)
	{
		using var response = await owner.Post("/api/v1/bots", settings);
		return new BotClient(owner, (await response.Read<BotState>()).Id, events);
	}

	private Task NextChange(BotState seen, CancellationToken cancellationToken) => events is null
		// A server in another process can only be asked again.
		? Task.Delay(5, cancellationToken)
		: events.Changed(id, seen.Version).WaitAsync(cancellationToken);
}
