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
		api.MapPut("/password", ChangePassword);
	}

	private static IResult SignIn(LoginRequest request, LoginService logins, HttpContext context, ILoggerFactory loggers) =>
		Answer(logins.SignIn(request.Password ?? "", AddressOf(context)), context, loggers);

	private static IResult SignOut(LoginService logins, HttpContext context)
	{
		if (LoginCookie.Read(context.Request) is { } token)
			logins.SignOut(token);
		LoginCookie.Delete(context);
		return TypedResults.NoContent();
	}

	private static IResult ChangePassword(
		PasswordRequest request, LoginService logins, HttpContext context, ILoggerFactory loggers) =>
		Answer(logins.ChangePassword(request.Current, request.New, AddressOf(context)), context, loggers);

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
				detail: "Too many wrong passwords. Wait a minute, then try again.");

		case SignInResult.NoPassword:
			return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
				detail: "No password is set yet. Run this on the server: sudo fossegrim-server set-password");

		case SignInResult.InvalidPassword:
			return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
				detail: $"The password must have {LoginService.MinPasswordLength} to {LoginService.MaxPasswordLength} characters.");

		default:
			LogWrongPassword(loggers.CreateLogger(typeof(LoginEndpoints).FullName!), AddressOf(context));
			return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, detail: "The password is wrong.");
		}
	}

	private static string AddressOf(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "";

	// In this form, so that tools such as fail2ban can read it.
	[LoggerMessage(LogLevel.Warning, "Wrong password from {Address}")]
	private static partial void LogWrongPassword(ILogger logger, string address);
}
