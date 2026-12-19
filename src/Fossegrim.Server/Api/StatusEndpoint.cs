using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Logins;
using Fossegrim.Media.Tools;
using Microsoft.Data.Sqlite;
using AccountRole = Fossegrim.Core.Logins.AccountRole;

namespace Fossegrim.Server.Api;

internal static class StatusEndpoint
{
	public static void MapStatus(this IEndpointRouteBuilder api)
	{
		api.MapGet("/status", Status).AllowAnonymous();
		api.MapGet("/server/status", Server);
	}

	private static StatusResponse Status(LoginService logins)
	{
		try
		{
			return new StatusResponse(Health.Healthy, logins.HasPassword(AccountRole.Admin));
		}
		catch (SqliteException)
		{
			return new StatusResponse(Health.Unhealthy, null);
		}
	}

	private static ServerStatus Server(BotService bots, ToolManager tools)
	{
		var (total, connected) = bots.Count();
		return new ServerStatus(ServerVersion.Text, new Contracts.BotCount(total, connected), tools.Status.ToContract());
	}
}
