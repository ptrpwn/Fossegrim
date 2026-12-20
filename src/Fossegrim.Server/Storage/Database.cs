using Microsoft.Data.Sqlite;

namespace Fossegrim.Server.Storage;

/// <summary>The SQLite database with a versioned schema.</summary>
internal sealed class Database(DataDirectory directory)
{
	// Version n of the schema is reached by running the first n scripts.
	// Scripts that were part of a release never change; a schema change is a new script at the end.
	private static readonly string[] Migrations =
	[
		"""
		CREATE TABLE devices (
			id TEXT PRIMARY KEY,
			name TEXT NOT NULL,
			role TEXT NOT NULL,
			token_hash TEXT NOT NULL UNIQUE,
			created_at INTEGER NOT NULL
		) STRICT;
		CREATE TABLE pairing_codes (
			code_hash TEXT PRIMARY KEY,
			role TEXT NOT NULL,
			expires_at INTEGER NOT NULL,
			failures INTEGER NOT NULL DEFAULT 0
		) STRICT;
		CREATE TABLE server_state (
			id INTEGER PRIMARY KEY CHECK (id = 1),
			any_device_ever_paired INTEGER NOT NULL,
			listen_address TEXT
		) STRICT;
		INSERT INTO server_state (id, any_device_ever_paired) VALUES (1, 0);
		""",
		"""
		ALTER TABLE server_state DROP COLUMN listen_address;
		ALTER TABLE server_state ADD COLUMN link_host TEXT;
		ALTER TABLE server_state ADD COLUMN link_port INTEGER;
		ALTER TABLE server_state ADD COLUMN certificate_fingerprint TEXT;
		CREATE TABLE server_settings (
			id INTEGER PRIMARY KEY CHECK (id = 1),
			network_access INTEGER NOT NULL
		) STRICT;
		INSERT INTO server_settings (id, network_access) VALUES (1, 0);
		""",
		"""
		CREATE TABLE bots (
			id TEXT PRIMARY KEY,
			server_address TEXT NOT NULL,
			nickname TEXT NOT NULL,
			channel TEXT,
			created_at INTEGER NOT NULL
		) STRICT;
		""",
		"""
		ALTER TABLE server_settings ADD COLUMN log_level TEXT NOT NULL DEFAULT 'Information';
		""",
		"""
		ALTER TABLE devices ADD COLUMN last_seen INTEGER NOT NULL DEFAULT 0;
		UPDATE devices SET last_seen = created_at;
		""",
		"""
		ALTER TABLE bots ADD COLUMN should_connect INTEGER NOT NULL DEFAULT 0;
		ALTER TABLE bots ADD COLUMN last_channel TEXT;
		""",
		"""
		CREATE TABLE queue_items (
			id TEXT PRIMARY KEY,
			bot_id TEXT NOT NULL REFERENCES bots (id) ON DELETE CASCADE,
			position INTEGER NOT NULL,
			link TEXT NOT NULL,
			requester_id TEXT NOT NULL,
			requester_name TEXT NOT NULL,
			track_source TEXT,
			track_link TEXT,
			track_title TEXT,
			track_duration_ms INTEGER,
			UNIQUE (bot_id, position)
		) STRICT;
		""",
		"""
		ALTER TABLE server_settings ADD COLUMN playlist_limit INTEGER NOT NULL DEFAULT 100;
		""",
		"""
		ALTER TABLE server_settings ADD COLUMN yt_dlp_source TEXT NOT NULL DEFAULT 'Managed';
		ALTER TABLE server_settings ADD COLUMN yt_dlp_path TEXT;
		ALTER TABLE server_settings ADD COLUMN yt_dlp_updates INTEGER NOT NULL DEFAULT 1;
		ALTER TABLE server_settings ADD COLUMN deno_path TEXT;
		""",
		"""
		ALTER TABLE server_settings ADD COLUMN now_playing_message INTEGER NOT NULL DEFAULT 1;
		""",
		"""
		CREATE TABLE history (
			id INTEGER PRIMARY KEY AUTOINCREMENT,
			bot_id TEXT NOT NULL REFERENCES bots (id) ON DELETE CASCADE,
			title TEXT NOT NULL,
			link TEXT NOT NULL,
			requester_name TEXT NOT NULL,
			played_at INTEGER NOT NULL
		) STRICT;
		CREATE INDEX history_of_bot ON history (bot_id, id);
		""",
		"""
		ALTER TABLE server_settings ADD COLUMN language TEXT NOT NULL DEFAULT 'English';
		""",
		"""
		ALTER TABLE bots ADD COLUMN chat_control TEXT NOT NULL DEFAULT 'Everyone';
		ALTER TABLE bots ADD COLUMN channel_only INTEGER NOT NULL DEFAULT 1;
		ALTER TABLE bots ADD COLUMN listeners_may_play INTEGER NOT NULL DEFAULT 1;
		CREATE TABLE dj_groups (
			bot_id TEXT NOT NULL REFERENCES bots (id) ON DELETE CASCADE,
			group_id TEXT NOT NULL,
			PRIMARY KEY (bot_id, group_id)
		) STRICT;
		CREATE TABLE dj_users (
			bot_id TEXT NOT NULL REFERENCES bots (id) ON DELETE CASCADE,
			unique_id TEXT NOT NULL,
			PRIMARY KEY (bot_id, unique_id)
		) STRICT;
		""",
		"""
		ALTER TABLE bots ADD COLUMN connect_on_start INTEGER NOT NULL DEFAULT 1;
		ALTER TABLE bots ADD COLUMN volume INTEGER NOT NULL DEFAULT 50;
		ALTER TABLE bots ADD COLUMN current_item TEXT;
		ALTER TABLE bots ADD COLUMN current_position_ms INTEGER;
		ALTER TABLE bots ADD COLUMN current_paused INTEGER;
		""",
		// From here on the schema is that of this fork. The web interface with its password takes the place of the paired
		// devices, and a bot keeps what it played.
		"""
		DROP TABLE devices;
		DROP TABLE pairing_codes;
		DROP TABLE server_state;
		ALTER TABLE server_settings DROP COLUMN network_access;
		CREATE TABLE web_account (
			id INTEGER PRIMARY KEY CHECK (id = 1),
			name TEXT NOT NULL,
			password_hash TEXT NOT NULL
		) STRICT;
		CREATE TABLE logins (
			token_hash TEXT PRIMARY KEY,
			last_use INTEGER NOT NULL
		) STRICT;
		ALTER TABLE bots ADD COLUMN repeat TEXT NOT NULL DEFAULT 'Off';
		CREATE TABLE played_items (
			id TEXT NOT NULL,
			bot_id TEXT NOT NULL REFERENCES bots (id) ON DELETE CASCADE,
			position INTEGER NOT NULL,
			link TEXT NOT NULL,
			requester_id TEXT NOT NULL,
			requester_name TEXT NOT NULL,
			track_source TEXT,
			track_link TEXT,
			track_title TEXT,
			track_duration_ms INTEGER,
			PRIMARY KEY (bot_id, position)
		) STRICT;
		""",
		// A second account, for an operator. The one there was is that of the admin, and whoever is signed in stays so.
		"""
		CREATE TABLE accounts (
			role TEXT PRIMARY KEY CHECK (role IN ('Admin', 'Operator')),
			name TEXT NOT NULL,
			password_hash TEXT NOT NULL
		) STRICT;
		INSERT INTO accounts (role, name, password_hash) SELECT 'Admin', name, password_hash FROM web_account;
		DROP TABLE web_account;
		CREATE TABLE new_logins (
			token_hash TEXT PRIMARY KEY,
			role TEXT NOT NULL,
			last_use INTEGER NOT NULL
		) STRICT;
		INSERT INTO new_logins (token_hash, role, last_use) SELECT token_hash, 'Admin', last_use FROM logins;
		DROP TABLE logins;
		ALTER TABLE new_logins RENAME TO logins;
		""",
		// The bots write as little as possible. Whoever wants to read every new track in the channel turns it on again.
		"""
		UPDATE server_settings SET now_playing_message = 0;
		""",
	];

	/// <summary>How many of the scripts the original Fossegrim has as well.</summary>
	private const int SharedMigrations = 14;

	/// <summary>Marks a database of this fork ("Foss"), so that one of a later original is not taken for one.</summary>
	private const int ApplicationId = 0x466F7373;

	// No pooling: the server and the set-password command use the same file from two processes,
	// and opening a local file is cheap enough.
	private readonly string connectionString = new SqliteConnectionStringBuilder
	{
		DataSource = directory.DatabaseFile,
		Pooling = false,
	}.ToString();

	public SqliteConnection Open()
	{
		var connection = new SqliteConnection(connectionString);
		connection.Open();
		return connection;
	}

	/// <summary>Brings an empty or older database to the current version of the schema.</summary>
	public void Migrate()
	{
		using var connection = Open();
		// Takes the write lock at once, so that two processes cannot migrate at the same time.
		using var transaction = connection.BeginTransaction(deferred: false);
		var version = ReadVersion(connection);
		Check(connection, version);
		foreach (var script in Migrations.Skip(version))
			connection.Execute(script);
		connection.Execute($"PRAGMA user_version = {Migrations.Length}");
		connection.Execute($"PRAGMA application_id = {ApplicationId}");
		transaction.Commit();
	}

	/// <summary>For commands that use the database of a server without changing its schema.</summary>
	public void RequireCurrentVersion()
	{
		if (!File.Exists(directory.DatabaseFile))
			throw new CommandException(
				$"There is no data of a server in {directory.Path}. Start the server once, or name its data directory with --data-dir.");
		using var connection = Open();
		var version = ReadVersion(connection);
		Check(connection, version);
		if (version < Migrations.Length)
			throw new CommandException(
				$"The database {directory.DatabaseFile} was written by an older version of Fossegrim. Start the server once to update it.");
	}

	private static int ReadVersion(SqliteConnection connection) => (int)connection.Scalar<long>("PRAGMA user_version");

	private void Check(SqliteConnection connection, int version)
	{
		if (version > SharedMigrations && connection.Scalar<long>("PRAGMA application_id") != ApplicationId)
			throw new CommandException(
				$"The database {directory.DatabaseFile} was written by a newer version of the original Fossegrim, which this server cannot read.");
		if (version > Migrations.Length)
			throw new CommandException($"The database {directory.DatabaseFile} was written by a newer version of Fossegrim.");
	}
}
