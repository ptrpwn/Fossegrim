namespace Fossegrim.Server.Logging;

/// <summary>Logs every request with its answer at Debug. Not the query, which may say what someone searched for.</summary>
internal static partial class RequestLogging
{
	public static void UseRequestLogging(this WebApplication app)
	{
		var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RequestLogging).FullName!);
		app.Use(async (context, next) =>
		{
			try
			{
				await next(context);
			}
			finally
			{
				if (logger.IsEnabled(LogLevel.Debug))
					LogRequest(logger, context.Request.Method, context.Request.Path, context.Response.StatusCode);
			}
		});
	}

	[LoggerMessage(LogLevel.Debug, "{Method} {Path}: {Status}")]
	private static partial void LogRequest(ILogger logger, string method, PathString path, int status);
}
