using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Fossegrim.Contracts;
using Fossegrim.Core.Logins;
using AccountRole = Fossegrim.Core.Logins.AccountRole;

namespace Fossegrim.Server.Api;

internal static partial class LoginEndpoints
{
	public static void MapLogin(this IEndpointRouteBuilder api)
	{
		api.MapPost("/login", SignIn).AllowAnonymous();
		api.MapPost("/logout", SignOut);
		api.MapGet("/account", (LoginService logins, ClaimsPrincipal user) =>
			new AccountResponse(logins.NameOf(user.Account), user.Account.ToContract()));
		api.MapPut("/account", ChangeAccount).ForAdmin();
		api.MapGet("/operator", Operator).ForAdmin();
		api.MapPut("/operator", ChangeOperator).ForAdmin();
	}

	private static IResult SignIn(LoginRequest request, LoginService logins, HttpContext context, ILoggerFactory loggers) =>
		Answer(logins.SignIn(request.Name ?? "", request.Password ?? "", VisitorOf(context)), context, loggers);

	private static IResult SignOut(LoginService logins, HttpContext context)
	{
		if (LoginCookie.Read(context.Request) is { } token)
			logins.SignOut(token);
		LoginCookie.Delete(context);
		return TypedResults.NoContent();
	}

	private static IResult ChangeAccount(
		AccountRequest request, LoginService logins, HttpContext context, ILoggerFactory loggers) =>
		Answer(logins.ChangeAccount(request.CurrentPassword, request.Name, request.Password, VisitorOf(context)), context, loggers);

	private static OperatorResponse Operator(LoginService logins) =>
		new(logins.NameOf(AccountRole.Operator), logins.HasPassword(AccountRole.Operator));

	private static IResult ChangeOperator(OperatorRequest request, LoginService logins) =>
		logins.SetPassword(AccountRole.Operator, request.Password) ? TypedResults.Ok(Operator(logins)) : InvalidPassword();

	private static IResult InvalidPassword() =>
		TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
			detail: $"The password must have {LoginService.MinPasswordLength} to {LoginService.MaxPasswordLength} characters.");

	private static Contracts.AccountRole ToContract(this AccountRole role) => role switch
	{
		AccountRole.Admin => Contracts.AccountRole.Admin,
		AccountRole.Operator => Contracts.AccountRole.Operator,
		_ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
	};

	private static IResult Answer(SignInResult result, HttpContext context, ILoggerFactory loggers)
	{
		switch (result)
		{
		case SignInResult.SignedIn(var token, var device):
			LoginCookie.Write(context, token);
			LoginCookie.WriteDevice(context, device);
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

		case SignInResult.NameTaken:
			return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
				detail: $"{LoginService.OperatorName} is the name of the other account. Choose another one.");

		case SignInResult.InvalidPassword:
			return InvalidPassword();

		default:
			LogFailed(loggers.CreateLogger(typeof(LoginEndpoints).FullName!), AddressOf(context));
			return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, detail: "The name or the password is wrong.");
		}
	}

	private static Visitor VisitorOf(HttpContext context) => new(NetworkOf(AddressOf(context)), LoginCookie.ReadDevice(context.Request));

	// An IPv4 address looks like ::ffff:192.0.2.1 to a server that listens for IPv6 as well.
	private static IPAddress? AddressOf(HttpContext context) =>
		context.Connection.RemoteIpAddress is { IsIPv4MappedToIPv6: true } mapped ? mapped.MapToIPv4() : context.Connection.RemoteIpAddress;

	/// <summary>
	/// The address, or with IPv6 the network it is in: every connection has a network of its own there, and could take
	/// another of its many addresses for each guess.
	/// </summary>
	internal static string NetworkOf(IPAddress? address) => address switch
	{
		null => "",
		{ AddressFamily: AddressFamily.InterNetworkV6 } => new IPNetwork(Network(address), NetworkBits).ToString(),
		_ => address.ToString(),
	};

	private const int NetworkBits = 64;

	private static IPAddress Network(IPAddress address)
	{
		var bytes = address.GetAddressBytes();
		bytes.AsSpan(NetworkBits / 8).Clear();
		return new IPAddress(bytes);
	}

	// In this form, so that tools such as fail2ban can read it.
	[LoggerMessage(LogLevel.Warning, "Failed login from {Address}")]
	private static partial void LogFailed(ILogger logger, IPAddress? address);
}
