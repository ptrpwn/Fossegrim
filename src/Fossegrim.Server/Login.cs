using System.Security.Claims;
using System.Text.Encodings.Web;
using Fossegrim.Core;
using Fossegrim.Core.Logins;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Fossegrim.Server;

/// <summary>Whoever is signed in to the web interface. There is one password, so all of them are the same to the bots.</summary>
internal static class WebUser
{
	public static Requester Requester { get; } = new("web", "Web", RequesterRole.Admin);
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
		if (!logins.IsSignedIn(token))
			return Task.FromResult(AuthenticateResult.Fail("The login has ended."));
		var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, WebUser.Requester.Name)], Scheme.Name);
		return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
	}
}
