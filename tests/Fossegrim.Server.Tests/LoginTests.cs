using System.Net;
using System.Net.Http.Json;
using Fossegrim.Core.Logins;
using Fossegrim.Server.Api;
using Fossegrim.Server.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Fossegrim.Server.Tests;

/// <summary>The account of the web interface, and the logins it gives.</summary>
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

		var cookies = response.Headers.GetValues("Set-Cookie").ToList();
		Assert.Equal(["fossegrim_login", "fossegrim_device"], cookies.Select(cookie => cookie.Split('=')[0]));
		Assert.All(cookies, cookie => Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase));
		Assert.All(cookies, cookie => Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase));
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

	[Theory]
	[InlineData(null, HttpStatusCode.Forbidden)]
	[InlineData("", HttpStatusCode.Forbidden)]
	[InlineData("root", HttpStatusCode.Forbidden)]
	[InlineData("admin", HttpStatusCode.NoContent)]
	// As a phone writes it.
	[InlineData("Admin ", HttpStatusCode.NoContent)]
	public async Task NameHasToBeRightToo(string? name, HttpStatusCode expected)
	{
		using var client = StartWithPassword().CreatePageClient();

		using var response = await InMemoryServer.SignIn(client, Password, name);

		Assert.Equal(expected, response.StatusCode);
	}

	[Fact]
	public async Task WrongNameAndWrongPasswordGetTheSameAnswer()
	{
		using var client = StartWithPassword().CreatePageClient();

		using var wrongName = await InMemoryServer.SignIn(client, Password, "root");
		using var wrongPassword = await InMemoryServer.SignIn(client, "wrong");

		Assert.Equal(await wrongPassword.Text(), await wrongName.Text());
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

	private const string Paused = "paused";
	private const string Wrong = "wrong";
	private const string SignedIn = "signed in";

	/// <summary>Many addresses that guess are paused together, but nobody can lock out a browser that signed in before.</summary>
	[Fact]
	public async Task StrangersCannotLockOutAKnownBrowser()
	{
		var server = StartWithPassword();
		using var known = server.CreatePageClient();
		(await InMemoryServer.SignIn(known, Password)).Dispose();
		(await known.Post("/api/v1/logout")).Dispose();
		var logins = server.Services.GetRequiredService<LoginService>();
		// So long that it is wrong at once, without the slow way over the hash.
		var wrong = new string('a', LoginService.MaxPasswordLength + 1);
		for (var i = 0; i < 50; i++)
			Assert.Equal(Wrong, Try(logins, wrong, new Visitor($"198.51.100.{i / 5}", null)));

		Assert.Equal(Paused, Try(logins, Password, new Visitor("203.0.113.5", null)));
		using (var stranger = await InMemoryServer.SignIn(server.CreatePageClient(), Password))
			Assert.Equal(HttpStatusCode.TooManyRequests, stranger.StatusCode);
		using (var response = await InMemoryServer.SignIn(known, Password))
			Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

		// Nor from changing the password meanwhile, which makes all other browsers strangers.
		using (var changed = await known.Put("/api/v1/account", new { currentPassword = Password, password = "another password" }))
			Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
		Assert.Equal(HttpStatusCode.OK, await Bots(known));
		using var later = await InMemoryServer.SignIn(known, "another password");
		Assert.Equal(HttpStatusCode.NoContent, later.StatusCode);
	}

	/// <summary>Its cookie may have been stolen.</summary>
	[Fact]
	public void KnownBrowserWaitsForItsOwnFailures()
	{
		var logins = StartWithPassword().Services.GetRequiredService<LoginService>();
		var known = new Visitor("203.0.113.5", DeviceFrom(logins, Password));
		for (var i = 0; i < 5; i++)
			Assert.Equal(Wrong, Try(logins, "wrong", known with { Network = $"198.51.100.{i}" }));

		Assert.Equal(Paused, Try(logins, Password, known));
		Assert.Equal(SignedIn, Try(logins, Password, known with { Device = null }));
	}

	[Fact]
	public void InventedDeviceDoesNotHelpToGuess()
	{
		var logins = StartWithPassword().Services.GetRequiredService<LoginService>();
		var real = DeviceFrom(logins, Password);
		string[] invented = ["", ".", "me", "me.me", real + ".", $"other{real}", real[..^1]];
		for (var i = 0; i < 5; i++)
			Assert.Equal(Wrong, Try(logins, "wrong", new Visitor("203.0.113.5", invented[i])));

		Assert.All(invented, device => Assert.Equal(Paused, Try(logins, Password, new Visitor("203.0.113.5", device))));
	}

	/// <summary>Whoever may be the operator gets no easier way to the password of the admin, nor does whoever knew an old one.</summary>
	[Fact]
	public void DeviceIsKnownToItsAccountAndPasswordOnly()
	{
		var server = StartWithPassword();
		server.SetPassword("pass me the salt", AccountRole.Operator);
		var logins = server.Services.GetRequiredService<LoginService>();
		string[] others = [DeviceFrom(logins, "pass me the salt", LoginService.OperatorName), DeviceFrom(logins, Password)];
		server.SetPassword("another password");
		for (var i = 0; i < 5; i++)
			Assert.Equal(Wrong, Try(logins, "wrong", new Visitor("203.0.113.5", null)));

		Assert.All(others, device => Assert.Equal(Paused, Try(logins, "another password", new Visitor("203.0.113.5", device))));
	}

	[Theory]
	[InlineData("203.0.113.5", "203.0.113.6", false)]
	[InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2:ffff::1", true)]
	[InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
	public void WholeNetworkCountsAsOneWithIPv6(string one, string other, bool isSame) =>
		Assert.Equal(isSame, LoginEndpoints.NetworkOf(IPAddress.Parse(one)) == LoginEndpoints.NetworkOf(IPAddress.Parse(other)));

	private static string DeviceFrom(LoginService logins, string password, string name = LoginService.FirstName) =>
		Assert.IsType<SignInResult.SignedIn>(logins.SignIn(name, password, new Visitor("192.0.2.1", null))).Device;

	private static string Try(LoginService logins, string password, Visitor visitor) =>
		logins.SignIn(LoginService.FirstName, password, visitor) switch
		{
			SignInResult.SignedIn => SignedIn,
			SignInResult.Paused => Paused,
			SignInResult.Wrong => Wrong,
			var other => other.ToString(),
		};

	/// <summary>The browser has to keep the cookie as long as the server keeps the login, also while a page is open all day.</summary>
	[Fact]
	public async Task BrowserKeepsALoginThatIsUsed()
	{
		var server = StartWithPassword();
		using var client = server.CreatePageClient();
		var token = TokenIn(await InMemoryServer.SignIn(client, Password));
		await using var page = await EventClient.Connect(client);
		using (var soon = await client.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken))
			Assert.False(soon.Headers.Contains("Set-Cookie"));

		Clock.Advance(TimeSpan.FromHours(12));
		// The server looks now and then whether an open page is still signed in, which is no use by the browser.
		await Eventually.Until(
			() =>
			{
				Clock.Advance(EventStream.KeepAlive);
				return Task.FromResult(page.KeptAlive);
			},
			times => times > 1);

		// A proxy may keep the files of the page, and must not keep a login with them.
		using (var file = await client.GetAsync("/app.js", TestContext.Current.CancellationToken))
			Assert.False(file.Headers.Contains("Set-Cookie"));
		Assert.Equal(token, TokenIn(await client.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken)));
		using var again = await client.GetAsync("/api/v1/bots", TestContext.Current.CancellationToken);
		Assert.False(again.Headers.Contains("Set-Cookie"));

		static string TokenIn(HttpResponseMessage response)
		{
			using (response)
			{
				var cookie = response.Headers.GetValues("Set-Cookie").First();
				Assert.Contains("max-age=7776000", cookie, StringComparison.Ordinal);
				Assert.True(response.Headers.CacheControl?.NoStore);
				return cookie.Split(';')[0];
			}
		}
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
	public async Task ChangedAccountEndsAllOtherLogins()
	{
		var server = StartWithPassword();
		using var other = server.CreateSignedInClient();
		using var client = server.CreatePageClient();
		(await InMemoryServer.SignIn(client, Password)).Dispose();

		using (var changed = await client.Put("/api/v1/account", new { currentPassword = Password, password = "another password" }))
			Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

		Assert.Equal(HttpStatusCode.OK, await Bots(client));
		Assert.Equal(HttpStatusCode.Unauthorized, await Bots(other));
		using var old = await InMemoryServer.SignIn(server.CreatePageClient(), Password);
		Assert.Equal(HttpStatusCode.Forbidden, old.StatusCode);
	}

	[Fact]
	public async Task NameCanBeChangedWithoutThePassword()
	{
		var server = StartWithPassword();
		using var client = server.CreateSignedInClient();
		Assert.Equal("admin", (await client.Get<Contracts.AccountResponse>("/api/v1/account")).Name);

		using (var changed = await client.Put("/api/v1/account", new { currentPassword = Password, name = " Bragi " }))
			Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

		using var before = await InMemoryServer.SignIn(server.CreatePageClient(), Password);
		Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
		using var now = await InMemoryServer.SignIn(server.CreatePageClient(), Password, "Bragi");
		Assert.Equal(HttpStatusCode.NoContent, now.StatusCode);
		// Whoever sets a new password on the server keeps the name.
		server.SetPassword("another password");
		using var later = await InMemoryServer.SignIn(server.CreatePageClient(), "another password", "bragi");
		Assert.Equal(HttpStatusCode.NoContent, later.StatusCode);
	}

	[Theory]
	[InlineData("wrong", "bragi", "another password", HttpStatusCode.Forbidden)]
	[InlineData(Password, "bragi", "1234567", HttpStatusCode.BadRequest)]
	[InlineData(Password, " ", "another password", HttpStatusCode.BadRequest)]
	public async Task AccountStaysWhenItCannotBeChanged(string current, string name, string changed, HttpStatusCode expected)
	{
		var server = StartWithPassword();
		using var client = server.CreateSignedInClient();

		using var response = await client.Put("/api/v1/account", new { currentPassword = current, name, password = changed });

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
