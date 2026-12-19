using System.Security.Claims;
using Fossegrim.Contracts;
using Fossegrim.Core.Settings;
using ServerSettings = Fossegrim.Core.Settings.ServerSettings;

namespace Fossegrim.Server.Api;

internal static partial class ServerSettingsEndpoint
{
	public static void MapServerSettings(this IEndpointRouteBuilder api)
	{
		api.MapGet("/server/settings", Read);
		api.MapPut("/server/settings", Change);
		api.MapPost("/server/tool-checks", CheckTools);
	}

	/// <summary>Has the tools checked now; answers with them as <c>GET /api/v1/status</c> shows them after the check.</summary>
	private static async Task<IResult> CheckTools(
		ServerSettingsService service, ClaimsPrincipal user, Media.Tools.ToolManager tools, CancellationToken cancellationToken) =>
		(await service.CheckTools(user.Requester, cancellationToken)).ToHttp(_ => TypedResults.Ok(tools.Status.ToContract()));

	private static IResult Read(ServerSettingsService service, ClaimsPrincipal user) =>
		service.Read(user.Requester).ToHttp(settings => Answer(settings));

	private static IResult Change(
		ServerSettingsRequest request, ServerSettingsService service, ClaimsPrincipal user,
		ILoggerFactory loggers)
	{
		var change = new ServerSettingsChange(
			request.Logging?.Level.ToCore(), request.Playlists?.Limit, request.YtDlp?.ToCore(),
			request.NowPlayingMessage?.Enabled, request.Language?.Code.ToCore());
		return service.Change(change, user.Requester).ToHttp(changed =>
		{
			LogChanged(loggers.CreateLogger(typeof(ServerSettingsEndpoint).FullName!),
				changed.LogLevel, changed.PlaylistLimit, changed.Tools,
				changed.NowPlayingMessage, changed.Language);
			return Answer(changed);
		});
	}

	private static IResult Answer(ServerSettings settings) =>
		TypedResults.Ok(new ServerSettingsResponse(
			new LoggingSettings(settings.LogLevel.ToContract()),
			new PlaylistSettings(settings.PlaylistLimit),
			settings.Tools.ToContract(),
			new NowPlayingMessageSettings(settings.NowPlayingMessage),
			new LanguageSettings(settings.Language.ToContract())));

	[LoggerMessage(LogLevel.Information,
		"The server settings were changed: log level {LogLevel}, playlist limit {PlaylistLimit}, tools {Tools}, now playing message {NowPlayingMessage}, language {Language}")]
	private static partial void LogChanged(
		ILogger logger, Core.Settings.ServerLogLevel logLevel, int playlistLimit,
		Core.Settings.ToolSettings tools, bool nowPlayingMessage, Core.Settings.Language language);
}
