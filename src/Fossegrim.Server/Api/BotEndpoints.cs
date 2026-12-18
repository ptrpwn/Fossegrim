using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using BotSettings = Fossegrim.Core.Bots.BotSettings;
using ServerGroup = Fossegrim.Contracts.ServerGroup;

namespace Fossegrim.Server.Api;

internal static partial class BotEndpoints
{
	private const int SearchResults = 10;

	public static void MapBots(this IEndpointRouteBuilder api)
	{
		var bots = api.MapGroup("/bots");

		bots.MapGet("", (BotService service) =>
			service.List(WebUser.Requester).ToHttp(list => TypedResults.Ok(list.Select(state => state.ToSummary()))));

		bots.MapPost("", (BotSettingsRequest request, BotService service) =>
			service.Create(request.Settings(), request.Passwords(), WebUser.Requester)
			.ToHttp(state => TypedResults.Created($"/api/v1/bots/{state.Id}/state", state.ToContract())));

		bots.MapDelete("/{id:guid}", async (Guid id, BotService service, ILoggerFactory loggers) =>
			(await service.Delete(id, WebUser.Requester)).ToHttp(deleted =>
			{
				LogDeleted(loggers.CreateLogger(typeof(BotEndpoints).FullName!), deleted.Nickname, deleted.Id);
				return TypedResults.NoContent();
			}));

		bots.MapGet("/{id:guid}/state", (Guid id, BotService service) =>
			service.State(id, WebUser.Requester).ToHttp(state => TypedResults.Ok(state.ToContract())));

		bots.MapPost("/{id:guid}/connect", async (Guid id, BotService service) =>
			(await service.Connect(id, WebUser.Requester)).ToHttp(Accepted));

		bots.MapPost("/{id:guid}/disconnect", async (Guid id, BotService service) =>
			(await service.Disconnect(id, WebUser.Requester)).ToHttp(Accepted));

		bots.MapGet("/{id:guid}/queue", (Guid id, BotService service) =>
			service.State(id, WebUser.Requester).ToHttp(state => TypedResults.Ok(state.Queue.ToContract())));

		bots.MapPost("/{id:guid}/queue", async (Guid id, EnqueueRequest request, BotService service) =>
			(await service.Enqueue(id, request.Query ?? "", request.Placement.ToCore(), WebUser.Requester))
			.ToHttp(item => TypedResults.Accepted($"/api/v1/bots/{id}/queue", new EnqueueResponse(item))));

		bots.MapDelete("/{id:guid}/queue", async (Guid id, BotService service) =>
			(await service.Clear(id, WebUser.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapPost("/{id:guid}/queue/shuffle", async (Guid id, BotService service) =>
			(await service.Shuffle(id, WebUser.Requester)).ToHttp(_ => TypedResults.NoContent()));

		// An item that is still looked up plays once it is found.
		bots.MapPost("/{id:guid}/queue/{itemId:guid}/play", async (Guid id, Guid itemId, BotService service) =>
			(await service.Jump(id, itemId, WebUser.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapGet("/{id:guid}/search", async (Guid id, string? term, BotService service) =>
			(await service.Search(id, term ?? "", SearchResults, WebUser.Requester)).ToHttp(found =>
				TypedResults.Ok(found.Select(track => new SearchResult(track.Title, track.Link, track.Duration)))));

		bots.MapDelete("/{id:guid}/queue/{itemId:guid}", async (Guid id, Guid itemId, BotService service) =>
			(await service.Remove(id, itemId, WebUser.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapPut("/{id:guid}/queue/{itemId:guid}/position",
			async (Guid id, Guid itemId, MoveRequest request, BotService service) =>
				(await service.Move(id, itemId, request.Position, WebUser.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapGet("/{id:guid}/history", (Guid id, BotService service) =>
			service.History(id, WebUser.Requester).ToHttp(history => TypedResults.Ok(history.Select(entry => entry.ToContract()))));

		var player = bots.MapGroup("/{id:guid}/player");

		// Resuming what is paused starts the queue when nothing plays, and the other way round.
		player.MapPost("/play", async (Guid id, BotService service) =>
			(await service.Play(id, WebUser.Requester)).ToHttp(Player));

		player.MapPost("/resume", async (Guid id, BotService service) =>
			(await service.Play(id, WebUser.Requester)).ToHttp(Player));

		player.MapPost("/pause", async (Guid id, BotService service) =>
			(await service.Pause(id, WebUser.Requester)).ToHttp(Player));

		player.MapPost("/stop", async (Guid id, BotService service) =>
			(await service.Stop(id, WebUser.Requester)).ToHttp(Player));

		player.MapPut("/volume", async (Guid id, VolumeRequest request, BotService service) =>
			(await service.SetVolume(id, request.Volume, WebUser.Requester)).ToHttp(Player));

		player.MapPost("/skip", async (Guid id, SkipRequest request, BotService service) =>
			(await service.Skip(id, request.CurrentItemId, WebUser.Requester)).ToHttp(Player));

		player.MapPost("/previous", async (Guid id, BotService service) =>
			(await service.Previous(id, WebUser.Requester)).ToHttp(Player));

		player.MapPut("/repeat", async (Guid id, RepeatRequest request, BotService service) =>
			(await service.SetRepeat(id, request.Mode.ToCore(), WebUser.Requester)).ToHttp(Player));

		player.MapPut("/position", async (Guid id, SeekRequest request, BotService service) =>
			(await service.Seek(id, request.CurrentItemId, request.Position, WebUser.Requester)).ToHttp(Player));

		bots.MapGet("/{id:guid}/settings", (Guid id, BotService service) =>
			service.Configuration(id, WebUser.Requester).ToHttp(current => TypedResults.Ok(current.ToContract())));

		bots.MapPut("/{id:guid}/settings", async (Guid id, BotSettingsRequest request, BotService service) =>
			(await service.Configure(id, request.Settings(), request.Passwords(), WebUser.Requester,
				keepConnectOnStart: request.ConnectOnStart is null))
			.ToHttp(changed => TypedResults.Ok(changed.ToContract())));

		bots.MapGet("/{id:guid}/roles", (Guid id, BotService service) =>
			service.Roles(id, WebUser.Requester).ToHttp(roles => TypedResults.Ok(roles.ToContract())));

		bots.MapPut("/{id:guid}/roles", async (Guid id, Contracts.ChatRoles request, BotService service) =>
			(await service.SetRoles(id, request.ToCore(), WebUser.Requester))
			.ToHttp(changed => TypedResults.Ok(changed.ToContract())));

		bots.MapGet("/{id:guid}/server-groups", async (Guid id, BotService service) =>
			(await service.ServerGroups(id, WebUser.Requester))
			.ToHttp(groups => TypedResults.Ok(groups.Select(group => new ServerGroup(group.Id, group.Name)))));

		bots.MapGet("/{id:guid}/online-users", async (Guid id, BotService service) =>
			(await service.OnlineUsers(id, WebUser.Requester))
			.ToHttp(users => TypedResults.Ok(users.Select(online => new OnlineUser(online.UniqueId, online.Nickname)))));

		bots.MapPut("/{id:guid}/identity", async (Guid id, ImportIdentityRequest request, BotService service) =>
			(await service.ImportIdentity(id, new Secret(request.Identity ?? ""), request.KeyOffset, WebUser.Requester))
			.ToHttp(_ => TypedResults.NoContent()));
	}

	/// <summary>The bot has started what was asked for; its state will tell how that goes on.</summary>
	private static IResult Accepted(Core.Bots.BotState state) =>
		TypedResults.Accepted($"/api/v1/bots/{state.Id}/state", state.ToContract());

	/// <summary>The player right after the command; its events tell how it goes on.</summary>
	private static IResult Player(PlayerView player) => TypedResults.Ok(player.ToContract());

	private static BotSettings Settings(this BotSettingsRequest request) =>
		new(request.ServerAddress ?? "", request.Nickname ?? "", request.Channel, request.ConnectOnStart ?? true);

	private static PasswordChanges Passwords(this BotSettingsRequest request) =>
		new(ToSecret(request.ServerPassword), ToSecret(request.ChannelPassword));

	private static Secret? ToSecret(string? value) => value is null ? null : new Secret(value);

	[LoggerMessage(LogLevel.Information, "Bot {Nickname} ({BotId}) was deleted")]
	private static partial void LogDeleted(ILogger logger, string nickname, Guid botId);
}
