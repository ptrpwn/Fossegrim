using System.Security.Claims;
using System.Text.Encodings.Web;
using Fossegrim.Core;
using Fossegrim.Core.Logins;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Fossegrim.Server;

/// <summary>
/// Whoever is signed in to the web interface. The bots know the account, but not its name, which would show up in the
/// TeamSpeak chat.
/// </summary>
internal static class WebUser
{
	private static readonly Requester Admin = new("web", "Web", RequesterRole.Admin);
	private static readonly Requester Operator = new("web-operator", "Operator", RequesterRole.Operator);

	extension(ClaimsPrincipal user)
	{
		public AccountRole Account => Enum.Parse<AccountRole>(
			user.FindFirstValue(ClaimTypes.Role) ?? throw new InvalidOperationException("Nobody is signed in."));

		public Requester Requester => user.Account switch
		{
			AccountRole.Admin => Admin,
			AccountRole.Operator => Operator,
			var other => throw new InvalidOperationException($"There is no account {other}."),
		};
	}

	/// <summary>For what no use case checks itself.</summary>
	public static RouteHandlerBuilder ForAdmin(this RouteHandlerBuilder endpoint) =>
		endpoint.RequireAuthorization(policy => policy.RequireRole(nameof(AccountRole.Admin)));
}

/// <summary>The cookie that stands for a login. No script can read it, and no other site can have it sent.</summary>
internal static class LoginCookie
{
	private const string Name = "fossegrim_login";

	public static string? Read(HttpRequest request) => request.Cookies[Name] is { Length: > 0 } token ? token : null;

	public static void Write(HttpContext context, string token) =>
		context.Response.Cookies.Append(Name, token, Options(context, LoginService.Lifetime));

	public static void Delete(HttpContext context) => context.Response.Cookies.Delete(Name, Options(context, null));

	private static CookieOptions Options(HttpContext context, TimeSpan? maxAge) => new()
	{
		HttpOnly = true,
		SameSite = SameSiteMode.Strict,
		Secure = context.Request.IsHttps,
		Path = "/",
		MaxAge = maxAge,
	};
}

/// <summary>Authenticates a request by the cookie of a login.</summary>
internal sealed class LoginCookieHandler(
	IOptionsMonitor<AuthenticationSchemeOptions> options,
	ILoggerFactory logger,
	UrlEncoder encoder,
	LoginService logins) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
	public const string SchemeName = "Login";

	protected override Task<AuthenticateResult> HandleAuthenticateAsync()
	{
		if (LoginCookie.Read(Request) is not { } token)
			return Task.FromResult(AuthenticateResult.NoResult());
		if (logins.SignedInAs(token) is not { } role)
			return Task.FromResult(AuthenticateResult.Fail("The login has ended."));
		var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
		return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
	}
}
