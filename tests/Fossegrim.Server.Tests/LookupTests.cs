using Fossegrim.Contracts;
using Fossegrim.Core.Media;

namespace Fossegrim.Server.Tests;

/// <summary>
/// Each lookup takes yt-dlp and its JavaScript runtime some 400 MB. So only two of what was added run at a time, however many
/// links someone adds at once, and one more for what plays next.
/// </summary>
public sealed class LookupTests : PlayerTest
{
	[Fact]
	public async Task LinksAreLookedUpTwoAtATimeAndInTheirOrder()
	{
		var (server, bot) = await StartWithBot();
		var held = await AddHeld(server, bot, 6);

		for (var done = 0; done < 6; done++)
		{
			var running = Math.Min(done + 2, 6);
			await Asked(server, running);
			held[done].SetResult();
			await Ready(bot, done + 1);
		}

		Assert.Equal(Enumerable.Range(1, 6).Select(LinkOf), server.Media.Resolved);
	}

	/// <summary>All of them share the memory of one machine.</summary>
	[Fact]
	public async Task BotsShareTheTwo()
	{
		var (server, bot) = await StartWithBot();
		using var owner = server.CreateSignedInClient();
		var other = await BotClient.Create(server, owner, new { serverAddress = "ts.example.net", nickname = "Second" });
		var held = await AddHeld(server, bot, 2);
		await Asked(server, 2);

		server.Media.Add(Zoo, "Me at the zoo");
		using (await other.Enqueue(Zoo))
		{
		}
		Assert.Equal(2, server.Media.Resolved.Count);

		held[1].SetResult();
		await Ready(other, 1);
		Assert.Equal([LinkOf(1), LinkOf(2), Zoo], server.Media.Resolved);
	}

	[Fact]
	public async Task WhatPlaysDoesNotWaitForThem()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		await Playing(server, bot);
		await AddHeld(server, bot, 5);
		await Asked(server, 3);

		// Now it needs a fresh stream.
		audio.End(TrackEndReason.Error);

		await audio.NextPlayed();
		Assert.Equal(3, server.Media.Resolved.Count);
	}

	/// <summary>Whoever asks for something right now does not wait for a list that someone else has added.</summary>
	[Fact]
	public async Task WhatShallPlayNowDoesNotWaitForThem()
	{
		var (server, bot) = await StartWithBot();
		var current = await Playing(server, bot);
		await AddHeld(server, bot, 5);
		await Asked(server, 3);
		server.Media.Add(Next, "Never Gonna Give You Up", TimeSpan.FromSeconds(213));

		using var response = await bot.Enqueue(Next, "now");

		var item = (await response.Read<EnqueueResponse>()).ItemId;
		Assert.NotEqual(current, item);
		await bot.Has(state => state.Player.Current?.Id == item, "with the one that shall play now");
	}

	/// <summary>Nobody waits for links that were removed again.</summary>
	[Fact]
	public async Task RemovedLinksAreNotLookedUp()
	{
		var (server, bot) = await StartWithBot();
		var held = await AddHeld(server, bot, 6);
		await Asked(server, 2);
		using (await bot.DeletePath("queue"))
		{
		}
		server.Media.Add(Zoo, "Me at the zoo");
		using (await bot.Enqueue(Zoo))
		{
		}

		held[0].SetResult();

		await Ready(bot, 1);
		Assert.Equal([LinkOf(1), LinkOf(2), Zoo], server.Media.Resolved);
	}

	[Fact]
	public async Task ServerStopsWhileLinksWait()
	{
		var (server, bot) = await StartWithBot();
		await AddHeld(server, bot, 6);
		await Asked(server, 2);

		await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

		Assert.Equal(2, server.Media.Resolved.Count);
	}

	private static string LinkOf(int number) => $"https://youtu.be/track{number}";

	/// <summary>Adds links that are found once their source is completed.</summary>
	private static async Task<TaskCompletionSource[]> AddHeld(InMemoryServer server, BotClient bot, int count)
	{
		var askedBefore = server.Media.Resolved.Count;
		var held = new TaskCompletionSource[count];
		for (var number = 1; number <= count; number++)
		{
			held[number - 1] = server.Media.Hold(LinkOf(number), $"Track {number}", TimeSpan.FromSeconds(100));
			using var response = await bot.Enqueue(LinkOf(number));
			response.EnsureSuccessStatusCode();
			// The second one does not have to wait either, and could be faster.
			if (number == 1)
				await Asked(server, askedBefore + 1);
		}
		return held;
	}

	/// <summary>Waits until so many links were asked for.</summary>
	private static Task Asked(InMemoryServer server, int count) =>
		Eventually.Until(() => Task.FromResult(server.Media.Resolved.Count == count));

	private static Task<BotState> Ready(BotClient bot, int count) =>
		bot.Has(state => state.Queue.Count(item => item.State == QueueItemState.Ready) == count, $"with {count} items resolved");
}
