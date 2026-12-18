using System.Net;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>What happens when a bot does not keep up. Its event sink holds it up, which a real one never does.</summary>
public sealed class BotMailboxTests : ServerTest
{
	private const int Capacity = 1000;
	private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

	[Fact]
	public async Task FullMailboxAnswers503()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), new { serverAddress = "ts.example.net", nickname = "Music" });
		using var hold = server.BotEvents.Hold = new ManualResetEventSlim();
		var held = bot.Connect();
		await server.BotEvents.Held;

		var requests = Enumerable.Range(0, Capacity + 1).Select(_ => bot.Connect()).ToList();
		using var refused = await await Task.WhenAny(requests);

		Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
		Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
		// Reading is still possible, and the others are only waiting.
		Assert.Equal(ConnectionState.Connecting, (await bot.State()).Connection.State);

		hold.Set();
		var responses = await Task.WhenAll(requests);
		Assert.Equal(Capacity, responses.Count(response => response.StatusCode == HttpStatusCode.Accepted));
		Assert.Equal(HttpStatusCode.Accepted, (await held).StatusCode);
		(await server.Voice.Connection.NextAttempt()).Succeed();
		await bot.Reaches(ConnectionState.Connected);
	}

	[Fact]
	public async Task BotThatDoesNotAnswerInTimeAnswers503()
	{
		var server = StartServer();
		var bot = await BotClient.Create(server, server.CreateSignedInClient(), new { serverAddress = "ts.example.net", nickname = "Music" });
		using var hold = server.BotEvents.Hold = new ManualResetEventSlim();
		var waiting = Clock.TimerStarts(ReplyTimeout);
		var held = bot.Connect();

		await waiting;
		Clock.Advance(ReplyTimeout);

		using var response = await held;
		Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
		hold.Set();
	}
}
