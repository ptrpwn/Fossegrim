using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Logins;
using Fossegrim.Media.Tools;
using Microsoft.Data.Sqlite;

namespace Fossegrim.Server.Api;

internal static class StatusEndpoint
{
	public static void MapStatus(this IEndpointRouteBuilder api)
	{
		api.MapGet("/status", Status).AllowAnonymous();
	}

	private static StatusResponse Status(LoginService logins, BotService bots, ToolManager tools)
	{
		var (total, connected) = bots.Count();
		var count = new Contracts.BotCount(total, connected);
		var found = tools.Status.ToContract();
		try
		{
			return new StatusResponse(ServerVersion.Text, Health.Healthy, logins.HasPassword, count, found);
		}
		catch (SqliteException)
		{
			return new StatusResponse(ServerVersion.Text, Health.Unhealthy, null, count, found);
		}
	}
}
