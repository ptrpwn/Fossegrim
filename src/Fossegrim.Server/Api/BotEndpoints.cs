using System.Security.Claims;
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

		bots.MapGet("", (BotService service, ClaimsPrincipal user) =>
			service.List(user.Requester).ToHttp(list => TypedResults.Ok(list.Select(state => state.ToSummary()))));

		bots.MapPost("", (BotSettingsRequest request, BotService service, ClaimsPrincipal user) =>
			service.Create(request.Settings(), request.Passwords(), user.Requester)
			.ToHttp(state => TypedResults.Created($"/api/v1/bots/{state.Id}/state", state.ToContract())));

		bots.MapDelete("/{id:guid}", async (Guid id, BotService service, ClaimsPrincipal user, ILoggerFactory loggers) =>
			(await service.Delete(id, user.Requester)).ToHttp(deleted =>
			{
				LogDeleted(loggers.CreateLogger(typeof(BotEndpoints).FullName!), deleted.Nickname, deleted.Id);
				return TypedResults.NoContent();
			}));

		bots.MapGet("/{id:guid}/state", (Guid id, BotService service, ClaimsPrincipal user) =>
			service.State(id, user.Requester).ToHttp(state => TypedResults.Ok(state.ToContract())));

		bots.MapPost("/{id:guid}/connect", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Connect(id, user.Requester)).ToHttp(Accepted));

		bots.MapPost("/{id:guid}/disconnect", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Disconnect(id, user.Requester)).ToHttp(Accepted));

		bots.MapGet("/{id:guid}/queue", (Guid id, BotService service, ClaimsPrincipal user) =>
			service.State(id, user.Requester).ToHttp(state => TypedResults.Ok(state.Queue.ToContract())));

		bots.MapPost("/{id:guid}/queue", async (Guid id, EnqueueRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.Enqueue(id, request.Query ?? "", request.Placement.ToCore(), user.Requester))
			.ToHttp(item => TypedResults.Accepted($"/api/v1/bots/{id}/queue", new EnqueueResponse(item))));

		bots.MapDelete("/{id:guid}/queue", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Clear(id, user.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapPost("/{id:guid}/queue/shuffle", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Shuffle(id, user.Requester)).ToHttp(_ => TypedResults.NoContent()));

		// An item that is still looked up plays once it is found.
		bots.MapPost("/{id:guid}/queue/{itemId:guid}/play", async (Guid id, Guid itemId, BotService service, ClaimsPrincipal user) =>
			(await service.Jump(id, itemId, user.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapGet("/{id:guid}/search", async (Guid id, string? term, BotService service, ClaimsPrincipal user) =>
			(await service.Search(id, term ?? "", SearchResults, user.Requester)).ToHttp(found =>
				TypedResults.Ok(found.Select(track => new SearchResult(track.Title, track.Link, track.Duration)))));

		bots.MapDelete("/{id:guid}/queue/{itemId:guid}", async (Guid id, Guid itemId, BotService service, ClaimsPrincipal user) =>
			(await service.Remove(id, itemId, user.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapPut("/{id:guid}/queue/{itemId:guid}/position",
			async (Guid id, Guid itemId, MoveRequest request, BotService service, ClaimsPrincipal user) =>
				(await service.Move(id, itemId, request.Position, user.Requester)).ToHttp(_ => TypedResults.NoContent()));

		bots.MapGet("/{id:guid}/history", (Guid id, BotService service, ClaimsPrincipal user) =>
			service.History(id, user.Requester).ToHttp(history => TypedResults.Ok(history.Select(entry => entry.ToContract()))));

		var player = bots.MapGroup("/{id:guid}/player");

		// Resuming what is paused starts the queue when nothing plays, and the other way round.
		player.MapPost("/play", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Play(id, user.Requester)).ToHttp(Player));

		player.MapPost("/resume", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Play(id, user.Requester)).ToHttp(Player));

		player.MapPost("/pause", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Pause(id, user.Requester)).ToHttp(Player));

		player.MapPost("/stop", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Stop(id, user.Requester)).ToHttp(Player));

		player.MapPut("/volume", async (Guid id, VolumeRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.SetVolume(id, request.Volume, user.Requester)).ToHttp(Player));

		player.MapPost("/skip", async (Guid id, SkipRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.Skip(id, request.CurrentItemId, user.Requester)).ToHttp(Player));

		player.MapPost("/previous", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.Previous(id, user.Requester)).ToHttp(Player));

		player.MapPut("/repeat", async (Guid id, RepeatRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.SetRepeat(id, request.Mode.ToCore(), user.Requester)).ToHttp(Player));

		player.MapPut("/position", async (Guid id, SeekRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.Seek(id, request.CurrentItemId, request.Position, user.Requester)).ToHttp(Player));

		bots.MapGet("/{id:guid}/settings", (Guid id, BotService service, ClaimsPrincipal user) =>
			service.Configuration(id, user.Requester).ToHttp(current => TypedResults.Ok(current.ToContract())));

		bots.MapPut("/{id:guid}/settings", async (Guid id, BotSettingsRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.Configure(id, request.Settings(), request.Passwords(), user.Requester,
				keepConnectOnStart: request.ConnectOnStart is null))
			.ToHttp(changed => TypedResults.Ok(changed.ToContract())));

		bots.MapGet("/{id:guid}/roles", (Guid id, BotService service, ClaimsPrincipal user) =>
			service.Roles(id, user.Requester).ToHttp(roles => TypedResults.Ok(roles.ToContract())));

		bots.MapPut("/{id:guid}/roles", async (Guid id, Contracts.ChatRoles request, BotService service, ClaimsPrincipal user) =>
			(await service.SetRoles(id, request.ToCore(), user.Requester))
			.ToHttp(changed => TypedResults.Ok(changed.ToContract())));

		bots.MapGet("/{id:guid}/server-groups", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.ServerGroups(id, user.Requester))
			.ToHttp(groups => TypedResults.Ok(groups.Select(group => new ServerGroup(group.Id, group.Name)))));

		bots.MapGet("/{id:guid}/online-users", async (Guid id, BotService service, ClaimsPrincipal user) =>
			(await service.OnlineUsers(id, user.Requester))
			.ToHttp(users => TypedResults.Ok(users.Select(online => new OnlineUser(online.UniqueId, online.Nickname)))));

		bots.MapPut("/{id:guid}/identity", async (Guid id, ImportIdentityRequest request, BotService service, ClaimsPrincipal user) =>
			(await service.ImportIdentity(id, new Secret(request.Identity ?? ""), request.KeyOffset, user.Requester))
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
