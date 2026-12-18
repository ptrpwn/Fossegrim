namespace Fossegrim.Contracts;

/// <summary>One entry of <c>GET /api/v1/bots/{id}/history</c>: the last 100 played tracks, newest first.</summary>
/// <param name="Link">The page of the track.</param>
/// <param name="RequestedBy">The name of the TeamSpeak user who asked for it, or of the web interface.</param>
/// <param name="PlayedAt">When it started to play.</param>
public sealed record HistoryEntry(string Title, string Link, string RequestedBy, DateTimeOffset PlayedAt);
