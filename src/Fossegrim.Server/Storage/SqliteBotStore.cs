using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using Microsoft.Data.Sqlite;

namespace Fossegrim.Server.Storage;

internal sealed class SqliteBotStore(Database database) : IBotStore
{
	// Both have the same columns. The current item is the first one of the queue.
	private const string QueueTable = "queue_items";
	private const string PlayedTable = "played_items";

	public IReadOnlyList<StoredBot> LoadAll()
	{
		using var connection = database.Open();
		var queues = LoadItems(connection, QueueTable);
		var played = LoadItems(connection, PlayedTable);
		var histories = connection.ToList(
			"SELECT bot_id, title, link, requester_name, played_at FROM history ORDER BY bot_id, id DESC",
			row => (Bot: row.GetGuid(0), Entry: new HistoryEntry(row.GetString(1), row.GetString(2), row.GetString(3),
				DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(4)))))
			.ToLookup(row => row.Bot, row => row.Entry);
		var djGroups = connection.ToList("SELECT bot_id, group_id FROM dj_groups ORDER BY rowid",
			row => (Bot: row.GetGuid(0), Group: row.GetString(1))).ToLookup(row => row.Bot, row => row.Group);
		var djUsers = connection.ToList("SELECT bot_id, unique_id FROM dj_users ORDER BY rowid",
			row => (Bot: row.GetGuid(0), User: row.GetString(1))).ToLookup(row => row.Bot, row => row.User);
		return connection.ToList(
			"""
			SELECT id, server_address, nickname, channel, should_connect, last_channel,
				chat_control, channel_only, listeners_may_play,
				connect_on_start, volume, current_item, current_position_ms, current_paused, repeat
			FROM bots ORDER BY created_at, rowid
			""",
			row => new StoredBot(
				row.GetGuid(0),
				new BotSettings(row.GetString(1), row.GetString(2), row.IsDBNull(3) ? null : row.GetString(3), row.GetBoolean(9)),
				new BotRuntime(row.GetBoolean(4), row.IsDBNull(5) ? null : row.GetString(5), row.GetInt32(10),
					row.IsDBNull(11)
						? null
						: new CurrentItem(row.GetGuid(11), TimeSpan.FromMilliseconds(row.GetInt64(12)), row.GetBoolean(13)),
					Enum.Parse<RepeatMode>(row.GetString(14))),
				new StoredPlaylist(queues[row.GetGuid(0)].ToList(), played[row.GetGuid(0)].ToList()),
				histories[row.GetGuid(0)].ToList(),
				new ChatRoles(Enum.Parse<ChatControl>(row.GetString(6)), djGroups[row.GetGuid(0)].ToList(),
					djUsers[row.GetGuid(0)].ToList(), row.GetBoolean(7), row.GetBoolean(8))));
	}

	private static ILookup<Guid, QueueItem> LoadItems(SqliteConnection connection, string table) => connection.ToList(
		$"""
		SELECT bot_id, id, link, requester_id, requester_name, track_source, track_link, track_title, track_duration_ms
		FROM {table} ORDER BY bot_id, position
		""",
		row => (Bot: row.GetGuid(0), Item: ReadItem(row)))
		.ToLookup(row => row.Bot, row => row.Item);

	public void SavePlaylist(Guid bot, StoredPlaylist playlist)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		SaveItems(connection, QueueTable, bot, playlist.Queue);
		SaveItems(connection, PlayedTable, bot, playlist.Played);
		transaction.Commit();
	}

	private static void SaveItems(SqliteConnection connection, string table, Guid bot, IReadOnlyList<QueueItem> items)
	{
		connection.Execute($"DELETE FROM {table} WHERE bot_id = $id", Id(bot));
		for (var position = 0; position < items.Count; position++)
		{
			var item = items[position];
			connection.Execute(
				$"""
				INSERT INTO {table} (id, bot_id, position, link, requester_id, requester_name,
					track_source, track_link, track_title, track_duration_ms)
				VALUES ($item, $id, $position, $link, $requesterId, $requesterName,
					$trackSource, $trackLink, $trackTitle, $trackDuration)
				""",
				[
					Id(bot),
					("$item", item.Id.ToString()),
					("$position", position),
					("$link", item.Link),
					("$requesterId", item.RequestedBy.Id),
					("$requesterName", item.RequestedBy.Name),
					("$trackSource", (object?)item.Track?.Source ?? DBNull.Value),
					("$trackLink", (object?)item.Track?.Link ?? DBNull.Value),
					("$trackTitle", (object?)item.Track?.Title ?? DBNull.Value),
					("$trackDuration", (object?)(long?)item.Track?.Duration?.TotalMilliseconds ?? DBNull.Value),
				]);
		}
	}

	public void AddToHistory(Guid bot, HistoryEntry entry)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		connection.Execute(
			"""
			INSERT INTO history (bot_id, title, link, requester_name, played_at)
			VALUES ($id, $title, $link, $requesterName, $playedAt)
			""",
			[
				Id(bot),
				("$title", entry.Title),
				("$link", entry.Link),
				("$requesterName", entry.RequestedBy),
				("$playedAt", entry.PlayedAt.ToUnixTimeMilliseconds()),
			]);
		connection.Execute(
			"""
			DELETE FROM history WHERE bot_id = $id AND id NOT IN (
				SELECT id FROM history WHERE bot_id = $id ORDER BY id DESC LIMIT $keep)
			""",
			[Id(bot), ("$keep", HistoryEntry.MaxEntries)]);
		transaction.Commit();
	}

	private static QueueItem ReadItem(SqliteDataReader row)
	{
		var track = row.IsDBNull(5)
			? null
			: new TrackInfo(row.GetString(5), row.GetString(6), row.GetString(7),
				row.IsDBNull(8) ? null : TimeSpan.FromMilliseconds(row.GetInt64(8)));
		return new QueueItem(row.GetGuid(1), row.GetString(2), new RequestedBy(row.GetString(3), row.GetString(4)), track);
	}

	public void Add(StoredBot bot, DateTimeOffset createdAt)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		connection.Execute(
			"""
			INSERT INTO bots (id, server_address, nickname, channel, connect_on_start, should_connect, last_channel,
				volume, current_item, current_position_ms, current_paused, repeat, created_at)
			VALUES ($id, $serverAddress, $nickname, $channel, $connectOnStart, $shouldConnect, $lastChannel,
				$volume, $currentItem, $currentPosition, $currentPaused, $repeat, $createdAt)
			""",
			[Id(bot.Id), .. Columns(bot.Settings), .. Columns(bot.Runtime), ("$createdAt", createdAt.ToUnixTimeMilliseconds())]);
		SaveRoles(connection, bot.Id, bot.Roles);
		transaction.Commit();
	}

	public void SaveSettings(Guid bot, BotSettings settings, ChatRoles roles)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		connection.Execute(
			"""
			UPDATE bots SET server_address = $serverAddress, nickname = $nickname, channel = $channel,
				connect_on_start = $connectOnStart
			WHERE id = $id
			""",
			[Id(bot), .. Columns(settings)]);
		SaveRoles(connection, bot, roles);
		transaction.Commit();
	}

	private static void SaveRoles(SqliteConnection connection, Guid bot, ChatRoles roles)
	{
		connection.Execute(
			"""
			UPDATE bots SET chat_control = $chatControl, channel_only = $channelOnly, listeners_may_play = $listenersMayPlay
			WHERE id = $id
			""",
			[
				Id(bot),
				("$chatControl", roles.Mode.ToString()),
				("$channelOnly", roles.ChannelOnly ? 1 : 0),
				("$listenersMayPlay", roles.ListenersMayPlay ? 1 : 0),
			]);
		connection.Execute("DELETE FROM dj_groups WHERE bot_id = $id", Id(bot));
		foreach (var group in roles.DjGroups)
			connection.Execute("INSERT INTO dj_groups (bot_id, group_id) VALUES ($id, $group)", [Id(bot), ("$group", group)]);
		connection.Execute("DELETE FROM dj_users WHERE bot_id = $id", Id(bot));
		foreach (var user in roles.DjUsers)
			connection.Execute("INSERT INTO dj_users (bot_id, unique_id) VALUES ($id, $user)", [Id(bot), ("$user", user)]);
	}

	public void Remove(Guid bot)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		foreach (var table in (string[])[QueueTable, PlayedTable, "history", "dj_groups", "dj_users"])
			connection.Execute($"DELETE FROM {table} WHERE bot_id = $id", Id(bot));
		connection.Execute("DELETE FROM bots WHERE id = $id", Id(bot));
		transaction.Commit();
	}

	public void SaveRuntime(Guid bot, BotRuntime runtime)
	{
		using var connection = database.Open();
		connection.Execute(
			"""
			UPDATE bots SET should_connect = $shouldConnect, last_channel = $lastChannel, volume = $volume,
				current_item = $currentItem, current_position_ms = $currentPosition, current_paused = $currentPaused,
				repeat = $repeat
			WHERE id = $id
			""",
			[Id(bot), .. Columns(runtime)]);
	}

	private static (string Name, object Value) Id(Guid bot) => ("$id", bot.ToString());

	private static (string Name, object Value)[] Columns(BotSettings settings) =>
	[
		("$serverAddress", settings.ServerAddress),
		("$nickname", settings.Nickname),
		("$channel", (object?)settings.Channel ?? DBNull.Value),
		("$connectOnStart", settings.ConnectOnStart ? 1 : 0),
	];

	private static (string Name, object Value)[] Columns(BotRuntime runtime) =>
	[
		("$shouldConnect", runtime.ShouldConnect ? 1 : 0),
		("$lastChannel", (object?)runtime.LastChannel ?? DBNull.Value),
		("$volume", runtime.Volume),
		("$currentItem", (object?)runtime.Current?.Item.ToString() ?? DBNull.Value),
		("$currentPosition", (object?)(long?)runtime.Current?.Position.TotalMilliseconds ?? DBNull.Value),
		("$currentPaused", runtime.Current is { } current ? current.PausedByUser ? 1 : 0 : (object)DBNull.Value),
		("$repeat", runtime.Repeat.ToString()),
	];
}
