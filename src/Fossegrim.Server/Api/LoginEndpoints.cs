using System.Globalization;
using Fossegrim.Contracts;
using Fossegrim.Core.Logins;

namespace Fossegrim.Server.Api;

internal static partial class LoginEndpoints
{
	public static void MapLogin(this IEndpointRouteBuilder api)
	{
		api.MapPost("/login", SignIn).AllowAnonymous();
		api.MapPost("/logout", SignOut);
		api.MapGet("/account", (LoginService logins) => new AccountResponse(logins.Name));
		api.MapPut("/account", ChangeAccount);
	}

	private static IResult SignIn(LoginRequest request, LoginService logins, HttpContext context, ILoggerFactory loggers) =>
		Answer(logins.SignIn(request.Name ?? "", request.Password ?? "", AddressOf(context)), context, loggers);

	private static IResult SignOut(LoginService logins, HttpContext context)
	{
		if (LoginCookie.Read(context.Request) is { } token)
			logins.SignOut(token);
		LoginCookie.Delete(context);
		return TypedResults.NoContent();
	}

	private static IResult ChangeAccount(
		AccountRequest request, LoginService logins, HttpContext context, ILoggerFactory loggers) =>
		Answer(logins.ChangeAccount(request.CurrentPassword, request.Name, request.Password, AddressOf(context)), context, loggers);

	private static IResult Answer(SignInResult result, HttpContext context, ILoggerFactory loggers)
	{
		switch (result)
		{
		case SignInResult.SignedIn(var token):
			LoginCookie.Write(context, token);
			return TypedResults.NoContent();

		case SignInResult.Paused(var retryAfter):
			context.Response.Headers.RetryAfter =
				((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
			return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests,
				detail: "Too many failed attempts. Wait a minute, then try again.");

		case SignInResult.NoPassword:
			return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
				detail: "No password is set yet. Run this on the server: sudo fossegrim-server set-password");

		case SignInResult.InvalidName:
			return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
				detail: $"The name must have 1 to {LoginService.MaxNameLength} characters.");

		case SignInResult.InvalidPassword:
			return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
				detail: $"The password must have {LoginService.MinPasswordLength} to {LoginService.MaxPasswordLength} characters.");

		default:
			LogFailed(loggers.CreateLogger(typeof(LoginEndpoints).FullName!), AddressOf(context));
			return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, detail: "The name or the password is wrong.");
		}
	}

	// An IPv4 address looks like ::ffff:192.0.2.1 to a server that listens for IPv6 as well.
	private static string AddressOf(HttpContext context) => context.Connection.RemoteIpAddress switch
	{
		null => "",
		{ IsIPv4MappedToIPv6: true } mapped => mapped.MapToIPv4().ToString(),
		var address => address.ToString(),
	};

	// In this form, so that tools such as fail2ban can read it.
	[LoggerMessage(LogLevel.Warning, "Failed login from {Address}")]
	private static partial void LogFailed(ILogger logger, string address);
}
