using System.Net;
using System.Text;
using System.Text.Json;

namespace Fossegrim.Server.Tests;

public sealed class ServerSettingsTests : ServerTest
{
	[Theory]
	[InlineData("{}")]
	[InlineData("""{"playlists":null}""")]
	[InlineData("""{"fromANewerClient":1}""")]
	public async Task WhatIsMissingStaysAsItIs(string change)
	{
		using var client = StartServer().CreateSignedInClient();
		using var first = await Put(client, """{"playlists":{"limit":7}}""");
		first.EnsureSuccessStatusCode();

		using var response = await Put(client, change);

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Contains("""{"limit":7}""", await response.Text(), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("")]
	[InlineData("null")]
	[InlineData("""{"playlists":{}}""")]
	[InlineData("""{"playlists":{"limit":null}}""")]
	[InlineData("""{"playlists":7}""")]
	public async Task MalformedChangeIsRefused(string change)
	{
		using var client = StartServer().CreateSignedInClient();

		using var response = await Put(client, change);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
	}

	[Fact]
	public async Task NoLoginNoSettings()
	{
		using var client = StartServer().CreatePageClient();

		using var read = await client.GetAsync("/api/v1/server/settings", TestContext.Current.CancellationToken);
		using var change = await Put(client, """{"playlists":{"limit":7}}""");

		Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
	}

	[Fact]
	public async Task PlaylistLimitIs100ByDefault()
	{
		using var owner = StartServer().CreateSignedInClient();

		Assert.Equal("""{"limit":100}""", await Playlists(owner));
	}

	[Fact]
	public async Task PlaylistLimitIsKeptAcrossRestarts()
	{
		var first = StartServer();
		using var owner = first.CreateSignedInClient();

		using var response = await Put(owner, """{"playlists":{"limit":25}}""");

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Equal("""{"limit":25}""", await Section(response, "playlists"));
		first.Dispose();
		using var ownerAfterRestart = StartServer().CreateSignedInClient();
		Assert.Equal("""{"limit":25}""", await Playlists(ownerAfterRestart));
	}

	[Theory]
	[InlineData("""{"playlists":{"limit":0}}""")]
	[InlineData("""{"playlists":{"limit":-1}}""")]
	[InlineData("""{"playlists":{"limit":1001}}""")]
	[InlineData("""{"playlists":{"limit":1.5}}""")]
	[InlineData("""{"playlists":{}}""")]
	[InlineData("""{"playlists":{"limit":"100"}}""")]
	public async Task PlaylistLimitOutsideOf1To1000IsRefused(string change)
	{
		using var owner = StartServer().CreateSignedInClient();

		using var response = await Put(owner, change);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
		Assert.Equal("""{"limit":100}""", await Playlists(owner));
	}

	[Fact]
	public async Task NowPlayingMessageIsOnUntilAnOwnerTurnsItOff()
	{
		var first = StartServer();
		using var owner = first.CreateSignedInClient();
		Assert.Equal("""{"enabled":true}""", await Section(await owner.GetAsync("/api/v1/server/settings",
			TestContext.Current.CancellationToken), "nowPlayingMessage"));

		using var response = await Put(owner, """{"nowPlayingMessage":{"enabled":false}}""");

		Assert.Equal("""{"enabled":false}""", await Section(response, "nowPlayingMessage"));
		first.Dispose();
		using var ownerAfterRestart = StartServer().CreateSignedInClient();
		Assert.Equal("""{"enabled":false}""", await Section(await ownerAfterRestart.GetAsync("/api/v1/server/settings",
			TestContext.Current.CancellationToken), "nowPlayingMessage"));
	}

	[Theory]
	[InlineData("""{"nowPlayingMessage":{}}""")]
	[InlineData("""{"nowPlayingMessage":false}""")]
	public async Task MalformedNowPlayingMessageIsRefused(string change)
	{
		using var owner = StartServer().CreateSignedInClient();

		using var response = await Put(owner, change);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
	}

	[Fact]
	public async Task LanguageIsEnglishUntilAnOwnerChoosesGerman()
	{
		var first = StartServer();
		using var owner = first.CreateSignedInClient();
		Assert.Equal("""{"code":"en"}""", await Section(await owner.GetAsync("/api/v1/server/settings",
			TestContext.Current.CancellationToken), "language"));

		using var response = await Put(owner, """{"language":{"code":"de"}}""");

		Assert.Equal("""{"code":"de"}""", await Section(response, "language"));
		first.Dispose();
		using var ownerAfterRestart = StartServer().CreateSignedInClient();
		Assert.Equal("""{"code":"de"}""", await Section(await ownerAfterRestart.GetAsync("/api/v1/server/settings",
			TestContext.Current.CancellationToken), "language"));
	}

	[Theory]
	[InlineData("""{"language":{}}""")]
	[InlineData("""{"language":"de"}""")]
	[InlineData("""{"language":{"code":"fr"}}""")]
	[InlineData("""{"language":{"code":"DE"}}""")]
	[InlineData("""{"language":{"code":1}}""")]
	[InlineData("""{"language":{"code":null}}""")]
	public async Task MalformedLanguageIsRefused(string change)
	{
		using var owner = StartServer().CreateSignedInClient();

		using var response = await Put(owner, change);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal("""{"code":"en"}""", await Section(await owner.GetAsync("/api/v1/server/settings",
			TestContext.Current.CancellationToken), "language"));
	}

	private static async Task<string> Playlists(HttpClient client)
	{
		using var response = await client.GetAsync("/api/v1/server/settings", TestContext.Current.CancellationToken);
		return await Section(response, "playlists");
	}

	private static async Task<string> Section(HttpResponseMessage response, string name)
	{
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		using var settings = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
		return settings.RootElement.GetProperty(name).GetRawText();
	}

	private static Task<HttpResponseMessage> Put(HttpClient client, string body) =>
		client.PutAsync("/api/v1/server/settings",
			new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
}
