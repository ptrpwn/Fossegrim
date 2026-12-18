-- The database of the original Fossegrim 0.13 (schema version 14) with one bot.
BEGIN TRANSACTION;
CREATE TABLE bots (
	id TEXT PRIMARY KEY,
	server_address TEXT NOT NULL,
	nickname TEXT NOT NULL,
	channel TEXT,
	created_at INTEGER NOT NULL
, should_connect INTEGER NOT NULL DEFAULT 0, last_channel TEXT, chat_control TEXT NOT NULL DEFAULT 'Everyone', channel_only INTEGER NOT NULL DEFAULT 1, listeners_may_play INTEGER NOT NULL DEFAULT 1, connect_on_start INTEGER NOT NULL DEFAULT 1, volume INTEGER NOT NULL DEFAULT 50, current_item TEXT, current_position_ms INTEGER, current_paused INTEGER) STRICT;
INSERT INTO "bots" VALUES('5b1f7a9e-6a0c-4c41-9d54-0f2a1f7c3b11','ts.example.net','Music','/122',1795000000000,0,NULL,'Everyone',1,1,1,50,NULL,NULL,NULL);
CREATE TABLE devices (
	id TEXT PRIMARY KEY,
	name TEXT NOT NULL,
	role TEXT NOT NULL,
	token_hash TEXT NOT NULL UNIQUE,
	created_at INTEGER NOT NULL
, last_seen INTEGER NOT NULL DEFAULT 0) STRICT;
INSERT INTO "devices" VALUES('d','PC','Owner','hash',1,1);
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
INSERT INTO "history" VALUES(1,'5b1f7a9e-6a0c-4c41-9d54-0f2a1f7c3b11','Me at the zoo','https://www.youtube.com/watch?v=jNQXAC9IVRw','Alice',1795000001000);
CREATE TABLE pairing_codes (
	code_hash TEXT PRIMARY KEY,
	role TEXT NOT NULL,
	expires_at INTEGER NOT NULL,
	failures INTEGER NOT NULL DEFAULT 0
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
INSERT INTO "queue_items" VALUES('0c5d9f5e-2f0b-4b0a-8f0c-7d1d5f1f2a22','5b1f7a9e-6a0c-4c41-9d54-0f2a1f7c3b11',0,'https://www.youtube.com/watch?v=jNQXAC9IVRw','alice-unique-id=','Alice','youtube','https://www.youtube.com/watch?v=jNQXAC9IVRw','Me at the zoo',19000);
CREATE TABLE server_settings (
	id INTEGER PRIMARY KEY CHECK (id = 1),
	network_access INTEGER NOT NULL
, log_level TEXT NOT NULL DEFAULT 'Information', playlist_limit INTEGER NOT NULL DEFAULT 100, yt_dlp_source TEXT NOT NULL DEFAULT 'Managed', yt_dlp_path TEXT, yt_dlp_updates INTEGER NOT NULL DEFAULT 1, deno_path TEXT, now_playing_message INTEGER NOT NULL DEFAULT 1, language TEXT NOT NULL DEFAULT 'English') STRICT;
INSERT INTO "server_settings" VALUES(1,0,'Information',100,'Managed',NULL,1,NULL,1,'English');
CREATE TABLE server_state (
	id INTEGER PRIMARY KEY CHECK (id = 1),
	any_device_ever_paired INTEGER NOT NULL, link_host TEXT, link_port INTEGER, certificate_fingerprint TEXT) STRICT;
INSERT INTO "server_state" VALUES(1,0,NULL,NULL,NULL);
CREATE INDEX history_of_bot ON history (bot_id, id);
COMMIT;
PRAGMA user_version = 14;
