-- The database of version 1.0.0, with an account and a login. The test puts in the hash of its password and of its login.
PRAGMA foreign_keys = OFF;
BEGIN TRANSACTION;
CREATE TABLE bots (
	id TEXT PRIMARY KEY,
	server_address TEXT NOT NULL,
	nickname TEXT NOT NULL,
	channel TEXT,
	created_at INTEGER NOT NULL
, should_connect INTEGER NOT NULL DEFAULT 0, last_channel TEXT, chat_control TEXT NOT NULL DEFAULT 'Everyone', channel_only INTEGER NOT NULL DEFAULT 1, listeners_may_play INTEGER NOT NULL DEFAULT 1, connect_on_start INTEGER NOT NULL DEFAULT 1, volume INTEGER NOT NULL DEFAULT 50, current_item TEXT, current_position_ms INTEGER, current_paused INTEGER, repeat TEXT NOT NULL DEFAULT 'Off') STRICT;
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
CREATE TABLE history (
	id INTEGER PRIMARY KEY AUTOINCREMENT,
	bot_id TEXT NOT NULL REFERENCES bots (id) ON DELETE CASCADE,
	title TEXT NOT NULL,
	link TEXT NOT NULL,
	requester_name TEXT NOT NULL,
	played_at INTEGER NOT NULL
) STRICT;
CREATE TABLE logins (
	token_hash TEXT PRIMARY KEY,
	last_use INTEGER NOT NULL
) STRICT;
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
CREATE TABLE server_settings (
	id INTEGER PRIMARY KEY CHECK (id = 1),
	log_level TEXT NOT NULL DEFAULT 'Information', playlist_limit INTEGER NOT NULL DEFAULT 100, yt_dlp_source TEXT NOT NULL DEFAULT 'Managed', yt_dlp_path TEXT, yt_dlp_updates INTEGER NOT NULL DEFAULT 1, deno_path TEXT, now_playing_message INTEGER NOT NULL DEFAULT 1, language TEXT NOT NULL DEFAULT 'English') STRICT;
INSERT INTO "server_settings" VALUES(1,'Information',100,'Managed',NULL,1,NULL,1,'English');
CREATE TABLE web_account (
	id INTEGER PRIMARY KEY CHECK (id = 1),
	name TEXT NOT NULL,
	password_hash TEXT NOT NULL
) STRICT;
CREATE INDEX history_of_bot ON history (bot_id, id);
INSERT INTO "web_account" VALUES(1,'Bragi','{password}');
INSERT INTO "logins" VALUES('{login}',{now});
COMMIT;
PRAGMA user_version = 15;
PRAGMA application_id = 1181709171;
