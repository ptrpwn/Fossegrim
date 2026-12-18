using System.Net;
using Fossegrim.Contracts;

namespace Fossegrim.Server.Tests;

/// <summary>Items of the queue are put at another place, so that they play earlier or later.</summary>
public sealed class QueueOrderTests : PlayerTest
{
	[Fact]
	public async Task ItemIsPutAtThePlaceAndTheOthersMoveAside()
	{
		var (server, bot) = await StartWithBot();
		var zoo = await Queued(server, bot, Zoo, "Me at the zoo");
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");
		var third = await Queued(server, bot, Third, "Gangnam Style");

		using var response = await bot.Put($"queue/{third}/position", new { position = 0 });

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal([third, zoo, next], (await bot.Queue()).Select(item => item.Id));
	}

	[Fact]
	public async Task PlaceBeyondTheEndIsTheLastOne()
	{
		var (server, bot) = await StartWithBot();
		var zoo = await Queued(server, bot, Zoo, "Me at the zoo");
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");

		using var response = await bot.Put($"queue/{zoo}/position", new { position = 99 });

		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal([next, zoo], (await bot.Queue()).Select(item => item.Id));
	}

	[Fact]
	public async Task NegativePlaceIsRefused()
	{
		var (server, bot) = await StartWithBot();
		var zoo = await Queued(server, bot, Zoo, "Me at the zoo");

		using var response = await bot.Put($"queue/{zoo}/position", new { position = -1 });

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
	}

	[Fact]
	public async Task CurrentItemIsNotInTheQueueToMove()
	{
		var (server, bot) = await StartWithBot();
		var current = await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");

		using var response = await bot.Put($"queue/{current}/position", new { position = 0 });

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	[Fact]
	public async Task ClientsHearOfTheNewOrder()
	{
		var (server, bot) = await StartWithBot();
		var zoo = await Queued(server, bot, Zoo, "Me at the zoo");
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");
		await using var events = await EventClient.Connect(server);

		using var response = await bot.Put($"queue/{next}/position", new { position = 0 });

		Assert.Equal([next, zoo], (await events.Next<PlaylistChanged>()).Queue.Select(item => item.Id));
	}
}
