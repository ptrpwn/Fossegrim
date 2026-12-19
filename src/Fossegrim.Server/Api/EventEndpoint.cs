using System.Security.Claims;
using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Logins;
using Fossegrim.Server.Events;

namespace Fossegrim.Server.Api;

internal static class EventEndpoint
{
	public static void MapEvents(this IEndpointRouteBuilder api) =>
		api.MapGet("/events", (BotService bots, EventStream events, LoginService logins, ClaimsPrincipal user, HttpContext context) =>
		{
			// Some proxies would otherwise collect events before they pass them on.
			context.Response.Headers["X-Accel-Buffering"] = "no";
			var token = LoginCookie.Read(context.Request);
			var account = user.Account;
			return TypedResults.ServerSentEvents(events.Follow(
				() => bots.List(user.Requester) is Result<IReadOnlyList<BotState>>.Ok(var all)
					? all.Select(state => state.ToContract())
					: [],
				() => token is not null && logins.SignedInAs(token) == account,
				seesSettings: account == AccountRole.Admin,
				context.RequestAborted));
		});
}
