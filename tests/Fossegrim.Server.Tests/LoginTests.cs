using System.Net;
using System.Net.Http.Json;
using Fossegrim.Core.Logins;

namespace Fossegrim.Server.Tests;

/// <summary>The password of the web interface, and the logins it gives.</summary>
public sealed class LoginTests : ServerTest
{
	private const string Password = "correct horse battery";

	private InMemoryServer StartWithPassword()
	{
		var server = StartServer();
		server.SetPassword(Password);
		return server;
	}

	[Fact]
	public async Task RightPasswordSignsInUntilSigningOut()
	{
		using var client = StartWithPassword().CreatePageClient();
		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(client));

		using (var signIn = await InMemoryServer.SignIn(client, Password))
			Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
		Assert.Equal(HttpStatusCode.OK, await Bots(client));

		using (var signOut = await client.Post("/api/v1/logout"))
			Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(client));
	}

	/// <summary>Signing out ends the login on the server, not only in the browser.</summary>
	[Fact]
	public async Task EndedLoginCannotBeUsedAgain()
	{
		var server = StartWithPassword();
		using var client = server.CreateSignedInClient();
		using var stolen = server.CreatePageClient();
		stolen.DefaultRequestHeaders.Add("Cookie", client.DefaultRequestHeaders.GetValues("Cookie"));
		Assert.Equal(HttpStatusCode.OK, await Bots(stolen));

		using var signOut = await client.Post("/api/v1/logout");

		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(stolen));
	}

	[Fact]
	public async Task NoScriptAndNoOtherSiteGetsTheCookie()
	{
		using var client = StartWithPassword().CreatePageClient();

		using var response = await InMemoryServer.SignIn(client, Password);

		var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
		Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("correct horse batterY")]
	public async Task WrongPasswordIsRefused(string? password)
	{
		using var client = StartWithPassword().CreatePageClient();

		using var response = await InMemoryServer.SignIn(client, password);

		Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
		Assert.False(response.Headers.Contains("Set-Cookie"));
		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(client));
	}

	[Fact]
	public async Task GuessingIsPausedForAMinute()
	{
		using var client = StartWithPassword().CreatePageClient();
		for (var i = 0; i < 5; i++)
			using (var wrong = await InMemoryServer.SignIn(client, "wrong"))
				Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

		using (var paused = await InMemoryServer.SignIn(client, Password))
		{
			Assert.Equal(HttpStatusCode.TooManyRequests, paused.StatusCode);
			Assert.Equal(TimeSpan.FromMinutes(1), paused.Headers.RetryAfter?.Delta);
		}
		Clock.Advance(TimeSpan.FromMinutes(1));

		using var response = await InMemoryServer.SignIn(client, Password);
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
	}

	[Fact]
	public async Task UnusedLoginEndsAndAUsedOneStays()
	{
		var server = StartWithPassword();
		using var used = server.CreateSignedInClient();
		using var unused = server.CreateSignedInClient();

		Clock.Advance(LoginService.Lifetime / 2);
		Assert.Equal(HttpStatusCode.OK, await Bots(used));
		Clock.Advance(LoginService.Lifetime / 2);

		Assert.Equal(HttpStatusCode.OK, await Bots(used));
		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(unused));
	}

	[Fact]
	public async Task ChangedPasswordEndsAllOtherLogins()
	{
		var server = StartWithPassword();
		using var other = server.CreateSignedInClient();
		using var client = server.CreatePageClient();
		(await InMemoryServer.SignIn(client, Password)).Dispose();

		using (var changed = await client.Put("/api/v1/password", new { current = Password, @new = "another password" }))
			Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

		Assert.Equal(HttpStatusCode.OK, await Bots(client));
		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(other));
		using var old = await InMemoryServer.SignIn(server.CreatePageClient(), Password);
		Assert.Equal(HttpStatusCode.Forbidden, old.StatusCode);
	}

	[Theory]
	[InlineData("wrong", "another password", HttpStatusCode.Forbidden)]
	[InlineData(Password, "1234567", HttpStatusCode.BadRequest)]
	public async Task PasswordStaysWhenItCannotBeChanged(string current, string changed, HttpStatusCode expected)
	{
		var server = StartWithPassword();
		using var client = server.CreateSignedInClient();

		using var response = await client.Put("/api/v1/password", new { current, @new = changed });

		Assert.Equal(expected, response.StatusCode);
		using var signIn = await InMemoryServer.SignIn(server.CreatePageClient(), Password);
		Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
	}

	/// <summary>Another page on the same host would have the cookie sent along, but cannot set the header.</summary>
	[Fact]
	public async Task ChangeWithoutTheHeaderOfTheOwnPagesIsRefused()
	{
		var server = StartWithPassword();
		using var client = server.CreateClient();

		using var response = await client.PostAsJsonAsync("/api/v1/login", new { password = Password }, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Contains("X-Fossegrim", await response.Text(), StringComparison.Ordinal);
	}

	private static async Task<HttpStatusCode> Bots(HttpClient client)
	{
		using var response = await client.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);
		return response.StatusCode;
	}
}
