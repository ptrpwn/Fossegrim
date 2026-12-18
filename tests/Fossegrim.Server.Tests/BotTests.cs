using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

public sealed class BotTests : ServerTest
{
	[Fact]
	public async Task CreatedBotIsListedAndStopped()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();

		using var response = await owner.Post("/api/v1/bots", NewBot);

		Assert.Equal(HttpStatusCode.Created, response.StatusCode);
		var created = await response.Read<BotState>();
		Assert.Equal($"/api/v1/bots/{created.Id}/state", response.Headers.Location?.ToString());
		var summary = Assert.Single(await owner.Get<BotSummary[]>("/api/v1/bots"));
		Assert.Equal(new BotSummary(created.Id, "Music", new BotConnection(ConnectionState.Stopped, null)), summary);
		var state = await owner.Get<BotState>($"/api/v1/bots/{created.Id}/state");
		Assert.Equivalent(created, state, strict: true);
		Assert.Equal(ConnectionState.Stopped, state.Connection.State);
	}

	[Fact]
	public async Task ListTellsOnlyWhichBotsThereAreAndHowTheyAreConnected()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		using (await owner.Post("/api/v1/bots", NewBot))
		{
		}

		using var list = JsonDocument.Parse(await owner.GetStringAsync("/api/v1/bots", TestContext.Current.CancellationToken));

		var bot = Assert.Single(list.RootElement.EnumerateArray());
		Assert.Equal(["connection", "id", "nickname"], bot.EnumerateObject().Select(property => property.Name).Order());
	}

	[Theory]
	[InlineData(null, "Music", null, null, "server address")]
	[InlineData("", "Music", null, null, "server address")]
	[InlineData("ts example net", "Music", null, null, "server address")]
	[InlineData("ts.example.net", null, null, null, "nickname")]
	[InlineData("ts.example.net", " Mu ", null, null, "nickname")]
	[InlineData("ts.example.net", "More than thirty characters long", null, null, "nickname")]
	[InlineData("ts.example.net", "Mu\nsic", null, null, "nickname")]
	[InlineData("ts.example.net", "Music", "Lob\nby", null, "channel")]
	[InlineData("ts.example.net", "Music", null, 256, "password")]
	public async Task InvalidSettingsAreRefused(string? serverAddress, string? nickname, string? channel, int? passwordLength, string mentions)
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var password = passwordLength is { } length ? new string('x', length) : null;

		using var response = await owner.Post("/api/v1/bots", new { serverAddress, nickname, channel, serverPassword = password });

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Contains(mentions, await response.Text());
		Assert.Empty(await owner.Get<BotSummary[]>("/api/v1/bots"));
	}

	[Theory]
	[InlineData("11111111-1111-1111-1111-111111111111")]
	[InlineData("1")]
	public async Task UnknownBotAnswers404(string id)
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();

		using var response = await owner.GetAsync($"/api/v1/bots/{id}/state", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	[Fact]
	public async Task BotsSurviveARestart()
	{
		var first = StartServer();
		using var owner = first.CreateSignedInClient();
		using var one = await owner.Post("/api/v1/bots", new { serverAddress = "ts.example.net", nickname = "First", channel = "Lobby" });
		using var two = await owner.Post("/api/v1/bots", new { serverAddress = "ts.example.net", nickname = "Second" });
		var before = await owner.Get<BotSummary[]>("/api/v1/bots");
		first.Dispose();

		using var later = StartServer().CreateSignedInClient();

		Assert.Equal(["First", "Second"], before.Select(bot => bot.Nickname));
		Assert.Equal(before, await later.Get<BotSummary[]>("/api/v1/bots"));
	}

	private static object NewBot { get; } = new { serverAddress = "ts.example.net", nickname = "Music", channel = "Lobby/Music" };
}
