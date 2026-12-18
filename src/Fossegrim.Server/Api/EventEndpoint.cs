using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Logins;
using Fossegrim.Server.Events;

namespace Fossegrim.Server.Api;

internal static class EventEndpoint
{
	public static void MapEvents(this IEndpointRouteBuilder api) =>
		api.MapGet("/events", (BotService bots, EventStream events, LoginService logins, HttpContext context) =>
		{
			// Some proxies would otherwise collect events before they pass them on.
			context.Response.Headers["X-Accel-Buffering"] = "no";
			var token = LoginCookie.Read(context.Request);
			return TypedResults.ServerSentEvents(events.Follow(
				() => bots.List(WebUser.Requester) is Result<IReadOnlyList<BotState>>.Ok(var all)
					? all.Select(state => state.ToContract())
					: [],
				() => token is not null && logins.IsSignedIn(token),
				context.RequestAborted));
		});
}
