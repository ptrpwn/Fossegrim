using System.Security.Claims;
using System.Text.Encodings.Web;
using Fossegrim.Core;
using Fossegrim.Core.Logins;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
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

/// <summary>
/// The cookie that stands for a login, and the one by which a browser that signed in before is known again. No script can
/// read them, and no other site can have them sent.
/// </summary>
internal static class LoginCookie
{
	private const string Name = "fossegrim_login";
	private const string DeviceName = "fossegrim_device";

	/// <summary>No browser keeps a cookie for longer.</summary>
	private static readonly TimeSpan DeviceLifetime = TimeSpan.FromDays(400);

	public static string? Read(HttpRequest request) => Read(request, Name);

	public static void Write(HttpContext context, string token)
	{
		context.Response.Cookies.Append(Name, token, Options(context, LoginService.Lifetime));
		// No proxy on the way may keep the answer, and the login with it, for someone else.
		context.Response.Headers.CacheControl = "no-store";
	}

	public static void Delete(HttpContext context) => context.Response.Cookies.Delete(Name, Options(context, null));

	public static string? ReadDevice(HttpRequest request) => Read(request, DeviceName);

	public static void WriteDevice(HttpContext context, string device) =>
		context.Response.Cookies.Append(DeviceName, device, Options(context, DeviceLifetime));

	private static string? Read(HttpRequest request, string name) => request.Cookies[name] is { Length: > 0 } value ? value : null;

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
		// What is for everyone, as the files of the pages, is no use of a login.
		if (Context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null || LoginCookie.Read(Request) is not { } token)
			return Task.FromResult(AuthenticateResult.NoResult());
		if (logins.Use(token, out var isExtended) is not { } role)
			return Task.FromResult(AuthenticateResult.Fail("The login has ended."));
		// Otherwise the browser would forget it some day, however often it is used.
		if (isExtended)
			LoginCookie.Write(Context, token);
		var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
		return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
	}
}
