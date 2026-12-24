using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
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
	/// Takes the description that says so.
	/// </summary>
	/// <param name="duration">19 seconds unless given.</param>
	/// <returns>The ID of the item.</returns>
	private protected static async Task<Guid> Playing(InMemoryServer server, BotClient bot, string link = Zoo,
		string title = "Me at the zoo", TimeSpan? duration = null)
	{
		server.Media.Add(link, title, duration ?? TimeSpan.FromSeconds(19));
		var connection = server.Voice.Connection;
		if (!connection.IsConnected)
			await ConnectSuccessfully(server, bot);
		using var response = await bot.Enqueue(link);
		var item = (await response.Read<EnqueueResponse>()).ItemId;
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();
		await bot.Has(state => state.Player is { State: PlayerState.Playing } player && player.Current?.Id == item, "playing the item");
		Assert.Equal(title, await connection.NextDescription());
		return item;
	}

	/// <summary>Lets the bots write each new track into their channel, which they do not at first.</summary>
	private protected static async Task AnnounceTracks(InMemoryServer server)
	{
		using var admin = server.CreateSignedInClient();
		(await admin.Put("/api/v1/server/settings", new { nowPlayingMessage = new { enabled = true } })).EnsureSuccessStatusCode();
	}

	/// <summary>
	/// Makes sure that the bot has written nothing since the last message that was taken: the next one answers a command
	/// that comes only now.
	/// </summary>
	/// <param name="sender">Someone who may control the bot; Alice unless given.</param>
	private protected static async Task WroteNothing(InMemoryServer server, ChatSender? sender = null)
	{
		sender ??= FakeVoiceConnection.Alice;
		server.Voice.Connection.Say("!volume 101", sender);
		Assert.Equal(new SentChat(sender.Private, "The volume goes from 0 to 100."), await server.Voice.Connection.NextChat());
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
