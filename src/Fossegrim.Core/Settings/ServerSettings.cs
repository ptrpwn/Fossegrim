namespace Fossegrim.Core.Settings;

/// <summary>Settings of the whole server that can be changed at runtime.</summary>
/// <param name="LogLevel">Takes effect at once.</param>
/// <param name="PlaylistLimit">How many tracks a playlist adds at most. Takes effect with the next playlist.</param>
/// <param name="Tools">Takes effect at once.</param>
/// <param name="NowPlayingMessage">
/// Whether the bots say in their channel what plays, which they do not at first. Takes effect with the next track.
/// </param>
/// <param name="Language">What the bots write in chat. Takes effect with the next message.</param>
public sealed record ServerSettings(
	ServerLogLevel LogLevel, int PlaylistLimit, ToolSettings Tools, bool NowPlayingMessage,
	Language Language)
{
	public const int DefaultPlaylistLimit = 100;
	public const int MaxPlaylistLimit = 1000;
}
