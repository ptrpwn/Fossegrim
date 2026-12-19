using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>Answer of <c>GET /api/v1/status</c>. Anyone can read it without signing in, so it says no more than needed.</summary>
/// <param name="PasswordSet">Whether anyone can sign in yet; <c>null</c> when the server cannot tell, because it is unhealthy.</param>
public sealed record StatusResponse(Health Health, bool? PasswordSet);

/// <summary>Answer of <c>GET /api/v1/server/status</c>.</summary>
/// <param name="Tools">The external programs. The server runs without them, but cannot play anything.</param>
public sealed record ServerStatus(string Version, BotCount Bots, ToolsStatus Tools);

[JsonConverter(typeof(JsonStringEnumConverter<Health>))]
public enum Health
{
	[JsonStringEnumMemberName("healthy")]
	Healthy,

	/// <summary>The server runs, but cannot read its data. Its log says why.</summary>
	[JsonStringEnumMemberName("unhealthy")]
	Unhealthy,
}

/// <param name="Connected">The bots that are on their TeamSpeak server.</param>
public sealed record BotCount(int Total, int Connected);

/// <param name="Deno">The JavaScript runtime that yt-dlp needs for YouTube.</param>
public sealed record ToolsStatus(ToolStatus YtDlp, ToolStatus Ffmpeg, ToolStatus Deno);

/// <param name="Version">What the program says its version is; <c>null</c> when it is missing or does not say.</param>
public sealed record ToolStatus(ToolState State, string? Version);

[JsonConverter(typeof(JsonStringEnumConverter<ToolState>))]
public enum ToolState
{
	/// <summary>The server has just started and is still looking.</summary>
	[JsonStringEnumMemberName("checking")]
	Checking,

	[JsonStringEnumMemberName("found")]
	Found,

	/// <summary>Not there, or it does not run. The server looks again once a day and when its settings change.</summary>
	[JsonStringEnumMemberName("missing")]
	Missing,

	/// <summary>
	/// Deno is older than yt-dlp needs, or yt-dlp failed in a way that means it is too old for YouTube. The server's own
	/// yt-dlp is then updated at once, if updates are on. yt-dlp is found again once a call of it succeeds.
	/// </summary>
	[JsonStringEnumMemberName("tooOld")]
	TooOld,
}
