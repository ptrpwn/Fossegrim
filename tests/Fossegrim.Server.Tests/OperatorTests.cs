using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Fossegrim.Contracts;
using Fossegrim.Core.Logins;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using AccountRole = Fossegrim.Core.Logins.AccountRole;

namespace Fossegrim.Server.Tests;

/// <summary>The second account of the web interface, which controls the music and nothing else.</summary>
public sealed partial class OperatorTests : ServerTest
{
	private const string AdminPassword = "correct horse battery";
	private const string OperatorPassword = "pass me the salt";

	private static readonly object Settings = new { serverAddress = "ts.example.net", nickname = "Music" };

	/// <summary>All that an operator may do. Anything new is refused until it is named here.</summary>
	private static readonly string[] Allowed =
	[
		"GET /api/v1/account",
		"POST /api/v1/logout",
		"GET /api/v1/server/status",
		"GET /api/v1/events",
		"GET /api/v1/bots",
		"GET /api/v1/bots/{id:guid}/state",
		"GET /api/v1/bots/{id:guid}/queue",
		"POST /api/v1/bots/{id:guid}/queue",
		"DELETE /api/v1/bots/{id:guid}/queue",
		"POST /api/v1/bots/{id:guid}/queue/shuffle",
		"POST /api/v1/bots/{id:guid}/queue/{itemId:guid}/play",
		"DELETE /api/v1/bots/{id:guid}/queue/{itemId:guid}",
		"PUT /api/v1/bots/{id:guid}/queue/{itemId:guid}/position",
		"GET /api/v1/bots/{id:guid}/search",
		"GET /api/v1/bots/{id:guid}/history",
		"POST /api/v1/bots/{id:guid}/player/play",
		"POST /api/v1/bots/{id:guid}/player/resume",
		"POST /api/v1/bots/{id:guid}/player/pause",
		"POST /api/v1/bots/{id:guid}/player/stop",
		"PUT /api/v1/bots/{id:guid}/player/volume",
		"POST /api/v1/bots/{id:guid}/player/skip",
		"POST /api/v1/bots/{id:guid}/player/previous",
		"PUT /api/v1/bots/{id:guid}/player/repeat",
		"PUT /api/v1/bots/{id:guid}/player/position",
	];

	[Fact]
	public async Task OperatorIsRefusedWhateverIsNotAllowed()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		using var client = server.CreateSignedInClient(AccountRole.Operator);
		var endpoints = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
			.Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal))
			.Where(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null)
			.SelectMany(endpoint => endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods
				.Select(method => $"{method} {endpoint.RoutePattern.RawText!.TrimEnd('/')}"))
			.ToList();
		Assert.Empty(Allowed.Except(endpoints));

		foreach (var endpoint in endpoints.Except(Allowed))
		{
			var (method, path) = endpoint.Split(' ') is [var first, var second] ? (first, second) : throw new InvalidOperationException();
			using var request = new HttpRequestMessage(new HttpMethod(method), Parameter().Replace(path, bot.Id.ToString()));
			if (method is "POST" or "PUT")
				request.Content = JsonContent.Create(BodyOf(path));
			using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
			Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{endpoint} answered {response.StatusCode}.");
		}

		Assert.Equal("Music", (await bot.State()).Nickname);
	}

	/// <summary>Bodies that would do something if the admin sent them.</summary>
	private static object BodyOf(string path) => path[(path.LastIndexOf('/') + 1)..] switch
	{
		"account" => new { currentPassword = AdminPassword, name = "Loki" },
		"operator" => new { password = OperatorPassword },
		"roles" => new { mode = "nobody", djGroups = Array.Empty<string>(), djUsers = Array.Empty<string>(), channelOnly = true, listenersMayPlay = false },
		"identity" => new { identity = "MCoDAgbAAgEgAiEA/nlJni5tVdlScGN7aNXC5c5W8wqv4dNYvyJWYa9H1qo=", keyOffset = 254 },
		_ => new { serverAddress = "ts.example.org", nickname = "Loki" },
	};

	[Fact]
	public async Task OperatorControlsTheMusic()
	{
		var server = StartServer();
		server.Media.Add("https://www.youtube.com/watch?v=jNQXAC9IVRw", "Me at the zoo");
		var admins = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		using var client = server.CreateSignedInClient(AccountRole.Operator);
		var path = $"/api/v1/bots/{admins.Id}";

		Assert.Equal(admins.Id, Assert.Single(await client.Get<BotSummary[]>("/api/v1/bots")).Id);
		using (var added = await client.Post($"{path}/queue", new { query = "https://www.youtube.com/watch?v=jNQXAC9IVRw" }))
			Assert.Equal(HttpStatusCode.Accepted, added.StatusCode);
		Assert.Equal("Operator", Assert.Single((await client.Get<BotState>($"{path}/state")).Queue).RequestedBy);
		using (var louder = await client.Put($"{path}/player/volume", new { volume = 70 }))
			Assert.Equal(HttpStatusCode.OK, louder.StatusCode);
		Assert.Equal(70, (await admins.State()).Player.Volume);
		using (var cleared = await client.DeleteAsync($"{path}/queue", TestContext.Current.CancellationToken))
			Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
	}

	/// <summary>The settings name the server, its channel and the DJs.</summary>
	[Fact]
	public async Task OperatorsPageHearsTheMusicButNotTheSettings()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), Settings);
		await using var events = await EventClient.Connect(server.CreateSignedInClient(AccountRole.Operator));

		using var changed = await bot.Put("settings", new { serverAddress = "ts.example.org", nickname = "Music", channel = "Secret" });
		Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
		using var louder = await bot.Put("player/volume", new { volume = 70 });

		// The next thing it hears is the one after the settings.
		Assert.Equal(70, (await events.Next<NowPlayingChanged>()).Player.Volume);
	}

	[Fact]
	public async Task NobodyIsOperatorUntilTheAdminSetsAPassword()
	{
		var server = StartServer();
		server.SetPassword(AdminPassword);
		using var admin = server.CreateSignedInClient();
		Assert.Equal(new OperatorResponse("operator", false), await admin.Get<OperatorResponse>("/api/v1/operator"));
		foreach (var guess in new[] { "", "operator", AdminPassword })
			using (var refused = await InMemoryServer.SignIn(server.CreatePageClient(), guess, LoginService.OperatorName))
				Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

		using (var set = await admin.Put("/api/v1/operator", new { password = OperatorPassword }))
			Assert.Equal(new OperatorResponse("operator", true), await set.Read<OperatorResponse>());

		using var page = server.CreatePageClient();
		using (var signedIn = await InMemoryServer.SignIn(page, OperatorPassword, "Operator "))
			Assert.Equal(HttpStatusCode.NoContent, signedIn.StatusCode);
		Assert.Equal(new AccountResponse("operator", Contracts.AccountRole.Operator), await page.Get<AccountResponse>("/api/v1/account"));
		Assert.Equal(new AccountResponse("admin", Contracts.AccountRole.Admin), await admin.Get<AccountResponse>("/api/v1/account"));
	}

	[Theory]
	[InlineData(LoginService.FirstName, OperatorPassword)]
	[InlineData(LoginService.OperatorName, AdminPassword)]
	[InlineData("root", OperatorPassword)]
	public async Task PasswordOfTheOtherAccountIsWrong(string name, string password)
	{
		var server = StartServer();
		server.SetPassword(AdminPassword);
		server.SetPassword(OperatorPassword, AccountRole.Operator);

		using var response = await InMemoryServer.SignIn(server.CreatePageClient(), password, name);

		Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
	}

	[Fact]
	public async Task NewPasswordOfOneAccountLeavesTheOtherSignedIn()
	{
		var server = StartServer();
		server.SetPassword(AdminPassword);
		server.SetPassword(OperatorPassword, AccountRole.Operator);
		using var admin = server.CreateSignedInClient();
		using var signedIn = server.CreateSignedInClient(AccountRole.Operator);

		using (var changed = await admin.Put("/api/v1/operator", new { password = "another password" }))
			Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, await Account(signedIn));
		Assert.Equal(HttpStatusCode.OK, await Account(admin));

		using var again = server.CreateSignedInClient(AccountRole.Operator);
		server.SetPassword("yet another password");
		Assert.Equal(HttpStatusCode.Unauthorized, await Account(admin));
		Assert.Equal(HttpStatusCode.OK, await Account(again));
	}

	/// <summary>An open page does not stay open as the old account.</summary>
	[Fact]
	public async Task EventsEndWithTheLoginOfTheOperator()
	{
		var server = StartServer();
		server.SetPassword(OperatorPassword, AccountRole.Operator);
		await using var events = await EventClient.Connect(server.CreateSignedInClient(AccountRole.Operator));

		server.SetPassword("another password", AccountRole.Operator);
		Clock.Advance(Events.EventStream.KeepAlive);

		await events.Closed;
	}

	[Fact]
	public async Task TooShortPasswordChangesNothing()
	{
		var server = StartServer();
		server.SetPassword(AdminPassword);
		using var admin = server.CreateSignedInClient();

		using var response = await admin.Put("/api/v1/operator", new { password = "1234567" });

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Contains("8 to 256 characters", await response.Text(), StringComparison.Ordinal);
		Assert.False((await admin.Get<OperatorResponse>("/api/v1/operator")).PasswordSet);
	}

	[Fact]
	public async Task AdminCannotTakeTheNameOfTheOperator()
	{
		var server = StartServer();
		server.SetPassword(AdminPassword);
		using var admin = server.CreateSignedInClient();

		using var response = await admin.Put("/api/v1/account", new { currentPassword = AdminPassword, name = " Operator" });

		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
		Assert.Equal("admin", (await admin.Get<AccountResponse>("/api/v1/account")).Name);
	}

	[Fact]
	public async Task SetPasswordCanSetThatOfTheOperator()
	{
		var server = StartServer();
		server.SetPassword(AdminPassword);
		using var admin = server.CreateSignedInClient();

		var run = await CommandRun.Start(["set-password", "--operator", "--data-dir", DataDirectory], Clock);

		Assert.Equal(0, run.ExitCode);
		Assert.Contains("operator", run.Output, StringComparison.Ordinal);
		using var response = await InMemoryServer.SignIn(server.CreatePageClient(), FirstStartTests.PasswordIn(run.Output), "operator");
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal(HttpStatusCode.OK, await Account(admin));
	}

	private static async Task<HttpStatusCode> Account(HttpClient client)
	{
		using var response = await client.GetAsync("/api/v1/account", TestContext.Current.CancellationToken);
		return response.StatusCode;
	}

	[GeneratedRegex(@"\{[^}]+\}")]
	private static partial Regex Parameter();
}
