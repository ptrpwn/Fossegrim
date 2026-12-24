using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>Answer of <c>GET</c> and <c>PUT /api/v1/server/settings</c>.</summary>
public sealed record ServerSettingsResponse(
	LoggingSettings Logging, PlaylistSettings Playlists, YtDlpSettings YtDlp,
	NowPlayingMessageSettings NowPlayingMessage, LanguageSettings Language);

/// <summary>Body of <c>PUT /api/v1/server/settings</c>. What is missing stays as it is.</summary>
public sealed record ServerSettingsRequest(
	LoggingSettings? Logging = null, PlaylistSettings? Playlists = null,
	YtDlpSettings? YtDlp = null, NowPlayingMessageSettings? NowPlayingMessage = null, LanguageSettings? Language = null);

/// <param name="Level">
/// How much the server and TeamSpeak connections log; takes effect at once. Logs of .NET itself only show warnings and errors.
/// </param>
public sealed record LoggingSettings([property: JsonRequired] ServerLogLevel Level);

/// <param name="Limit">How many tracks a playlist adds at most, 1 to 1000; 100 at first. Takes effect with the next playlist.</param>
public sealed record PlaylistSettings([property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Limit);

/// <param name="Enabled">
/// Whether the bots say "Now playing: title, requested by name" in their channel; off at first. Takes effect with the next
/// track. The description of a bot shows the title either way.
/// </param>
public sealed record NowPlayingMessageSettings([property: JsonRequired] bool Enabled);

/// <param name="Code">What the bots write in chat; English at first. Takes effect with the next message.</param>
public sealed record LanguageSettings([property: JsonRequired] Language Code);

/// <summary>The languages as ISO 639-1 codes: <c>en</c>, <c>de</c>.</summary>
[JsonConverter(typeof(LanguageConverter))]
public enum Language
{
	English,
	German,
}

public sealed class LanguageConverter : JsonConverter<Language>
{
	public override Language Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		reader.TokenType == JsonTokenType.String ? reader.GetString() switch
		{
			"en" => Language.English,
			"de" => Language.German,
			_ => throw new JsonException("Unknown language."),
		} : throw new JsonException("Unknown language.");

	public override void Write(Utf8JsonWriter writer, Language value, JsonSerializerOptions options) =>
		writer.WriteStringValue(value switch
		{
			Language.English => "en",
			Language.German => "de",
			_ => throw new JsonException("Unknown language."),
		});
}

/// <summary>Which yt-dlp the server runs, and the JavaScript runtime it gives to yt-dlp. Takes effect at once.</summary>
/// <param name="Source">The server's own copy of the official release, or one installed on the machine.</param>
/// <param name="Path">
/// The full path of the yt-dlp on the machine; <c>null</c> to look for <c>yt-dlp</c> on the search path of the server.
/// Only used with <see cref="YtDlpSource.System"/>.
/// </param>
/// <param name="Updates">
/// Whether the server keeps its own copy up to date: it asks GitHub on start and once a day. Off, the server never
/// contacts GitHub.
/// </param>
/// <param name="DenoPath">The full path of Deno; <c>null</c> to look for <c>deno</c> on the search path of the server.</param>
public sealed record YtDlpSettings(
	[property: JsonRequired] YtDlpSource Source,
	string? Path,
	[property: JsonRequired] bool Updates,
	string? DenoPath);

/// <summary>Only the names. .NET's converter for enums would also take numbers.</summary>
[JsonConverter(typeof(YtDlpSourceConverter))]
public enum YtDlpSource
{
	Managed,
	System,
}

public sealed class YtDlpSourceConverter : JsonConverter<YtDlpSource>
{
	public override YtDlpSource Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		reader.TokenType == JsonTokenType.String ? reader.GetString() switch
		{
			"managed" => YtDlpSource.Managed,
			"system" => YtDlpSource.System,
			_ => throw new JsonException("Unknown source of yt-dlp."),
		} : throw new JsonException("Unknown source of yt-dlp.");

	public override void Write(Utf8JsonWriter writer, YtDlpSource value, JsonSerializerOptions options) =>
		writer.WriteStringValue(value.ToString().ToLowerInvariant());
}

[JsonConverter(typeof(ServerLogLevelConverter))]
public enum ServerLogLevel
{
	Trace,
	Debug,
	Information,
	Warning,
	Error,
	Critical,
}

/// <summary>
/// Only the lower-case names. .NET's converter for enums would also take numbers and lists of names, which stand for
/// levels that do not exist.
/// </summary>
public sealed class ServerLogLevelConverter : JsonConverter<ServerLogLevel>
{
	private static readonly Dictionary<string, ServerLogLevel> Levels = Enum.GetValues<ServerLogLevel>().ToDictionary(NameOf);

	public override ServerLogLevel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		reader.TokenType == JsonTokenType.String && Levels.TryGetValue(reader.GetString()!, out var level)
			? level
			: throw new JsonException("Unknown log level.");

	public override void Write(Utf8JsonWriter writer, ServerLogLevel value, JsonSerializerOptions options) =>
		writer.WriteStringValue(NameOf(value));

	private static string NameOf(ServerLogLevel level) => level.ToString().ToLowerInvariant();
}
