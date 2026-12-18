using Fossegrim.Core.Settings;

namespace Fossegrim.Server.Storage;

internal sealed class SqliteServerSettingsStore(Database database) : IServerSettingsStore
{
	public ServerSettings Load()
	{
		using var connection = database.Open();
		return connection.SingleOrDefault(
			"""
			SELECT log_level, playlist_limit, yt_dlp_source, yt_dlp_path, yt_dlp_updates, deno_path,
				now_playing_message, language
			FROM server_settings
			""",
			row => new ServerSettings(
				Enum.Parse<Core.Settings.ServerLogLevel>(row.GetString(0)),
				row.GetInt32(1),
				new ToolSettings(
					Enum.Parse<Core.Settings.YtDlpSource>(row.GetString(2)),
					row.IsDBNull(3) ? null : row.GetString(3),
					row.GetBoolean(4),
					row.IsDBNull(5) ? null : row.GetString(5)),
				row.GetBoolean(6),
				Enum.Parse<Core.Settings.Language>(row.GetString(7))))!;
	}

	public void Save(ServerSettings settings)
	{
		using var connection = database.Open();
		connection.Execute(
			"""
			UPDATE server_settings SET log_level = $logLevel, playlist_limit = $playlistLimit,
				yt_dlp_source = $ytDlpSource, yt_dlp_path = $ytDlpPath, yt_dlp_updates = $ytDlpUpdates, deno_path = $denoPath,
				now_playing_message = $nowPlayingMessage, language = $language
			""",
			("$logLevel", settings.LogLevel.ToString()),
			("$playlistLimit", settings.PlaylistLimit),
			("$ytDlpSource", settings.Tools.YtDlp.ToString()),
			("$ytDlpPath", (object?)settings.Tools.YtDlpPath ?? DBNull.Value),
			("$ytDlpUpdates", settings.Tools.YtDlpUpdates),
			("$denoPath", (object?)settings.Tools.DenoPath ?? DBNull.Value),
			("$nowPlayingMessage", settings.NowPlayingMessage),
			("$language", settings.Language.ToString()));
	}
}
