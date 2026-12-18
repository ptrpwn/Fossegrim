using Fossegrim.Contracts;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>Base of tests about what a bot plays.</summary>
public abstract class PlayerTest : BotTest
{
	private protected const string Zoo = "https://www.youtube.com/watch?v=jNQXAC9IVRw";
	private protected const string Next = "https://youtu.be/dQw4w9WgXcQ";
	private protected const string Third = "https://youtu.be/9bZkp7q19f0";

	/// <summary>
	/// Connects the bot if it is not, and plays the link from the API until its audio has started.
	/// Takes the chat message and description that say so.
	/// </summary>
	/// <returns>The ID of the item.</returns>
	private protected static async Task<Guid> Playing(InMemoryServer server, BotClient bot, string link = Zoo,
		string title = "Me at the zoo")
	{
		server.Media.Add(link, title, TimeSpan.FromSeconds(19));
		var connection = server.Voice.Connection;
		if (!connection.IsConnected)
			await ConnectSuccessfully(server, bot);
		using var response = await bot.Enqueue(link);
		var item = (await response.Read<EnqueueResponse>()).ItemId;
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();
		await bot.Has(state => state.Player is { State: PlayerState.Playing } player && player.Current?.Id == item, "playing the item");
		Assert.StartsWith("Now playing:", (await connection.NextChat()).Text);
		Assert.Equal(title, await connection.NextDescription());
		return item;
	}

	/// <summary>Adds a link to the queue from the API and waits until it is resolved.</summary>
	private protected static async Task<Guid> Queued(InMemoryServer server, BotClient bot, string link, string title)
	{
		server.Media.Add(link, title, TimeSpan.FromSeconds(213));
		using var response = await bot.Enqueue(link);
		var item = (await response.Read<EnqueueResponse>()).ItemId;
		await bot.Has(state => state.Queue.Any(queued => queued.Id == item && queued.State == QueueItemState.Ready), "with the item resolved");
		return item;
	}
}
