using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>Streams that break off or cannot be opened.</summary>
public sealed class BrokenStreamTests : PlayerTest
{
	[Fact]
	public async Task StreamThatBreaksOffIsTriedOnceMoreWithAFreshStreamAtThePosition()
	{
		var (server, bot) = await StartWithBot();
		await AnnounceTracks(server);
		var audio = server.Voice.Connection.FakeAudio;
		var item = await Playing(server, bot);
		await server.Media.NextOpened();
		audio.Progress(TimeSpan.FromSeconds(7));
		await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(7), "at 7 seconds");

		audio.End(TrackEndReason.Error);

		var opened = await server.Media.NextOpened();
		Assert.Equal(TimeSpan.FromSeconds(7), opened.Start);
		Assert.Equal(2, server.Media.Streamed.Count);
		Assert.Same(opened, await audio.NextPlayed());
		audio.Start();
		audio.Progress(TimeSpan.FromSeconds(1));
		var state = await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(8), "at 8 seconds");
		Assert.Equal((PlayerState.Playing, item), (state.Player.State, state.Player.Current?.Id));
		// It goes on; it does not start again.
		Assert.Single(server.Voice.Connection.SentChats);
	}

	[Fact]
	public async Task StreamThatBreaksOffAgainIsSkippedWithAMessage()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		var item = await Playing(server, bot);
		var second = await Queued(server, bot, Next, "Never Gonna Give You Up");
		await using var events = await EventClient.Connect(server);
		connection.FakeAudio.End(TrackEndReason.Error);
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();

		connection.FakeAudio.End(TrackEndReason.Error);

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Skipped Me at the zoo: The stream broke off."), await connection.NextChat());
		var notification = await events.NextOf<Notification>();
		Assert.Equal(new Notification(NotificationKind.TrackSkipped, "Track skipped: Me at the zoo. The stream broke off.", bot.Id)
		{
			Track = "Me at the zoo",
			Reason = PlaybackProblem.StreamBroke,
		}, notification);
		await connection.FakeAudio.NextPlayed();
		Assert.Equal(second, (await bot.State()).Player.Current?.Id);
	}

	/// <summary>In a mix or a live stream of many hours, the connection breaks more than once.</summary>
	[Fact]
	public async Task LongMixGoesOnAfterEveryBreak()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		var item = await Playing(server, bot, Zoo, "Ten hours at the zoo", TimeSpan.FromHours(10));
		await server.Media.NextOpened();
		for (var hour = 1; hour <= 5; hour++)
		{
			audio.Progress(TimeSpan.FromHours(1));
			await bot.Has(state => state.Player.Position == TimeSpan.FromHours(hour), "an hour further on");

			audio.End(TrackEndReason.Error);

			Assert.Equal(TimeSpan.FromHours(hour), (await server.Media.NextOpened()).Start);
			await audio.NextPlayed();
			audio.Start();
			Assert.Equal(item, (await bot.Plays(PlayerState.Playing)).Player.Current?.Id);
		}
		Assert.Empty(server.Voice.Connection.SentChats);
	}

	[Fact]
	public async Task StreamThatCannotBeOpenedIsSkippedWithAMessage()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		server.Media.Add(Zoo, "Me at the zoo");
		server.Media.BreakStream(Zoo, "The video is private.");
		await ConnectSuccessfully(server, bot);
		await using var events = await EventClient.Connect(server);

		using var response = await bot.Enqueue(Zoo);

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Skipped Me at the zoo: The video is private."), await connection.NextChat());
		var notification = await events.NextOf<Notification>();
		Assert.Equal(new Notification(NotificationKind.TrackSkipped, "Track skipped: Me at the zoo. The video is private.", bot.Id)
		{
			Track = "Me at the zoo",
			Reason = PlaybackProblem.Unavailable,
			SourceSays = "The video is private.",
		}, notification);
		await bot.Plays(PlayerState.Idle);
		Assert.Single(server.Media.Streamed);
	}

	[Fact]
	public async Task OfSeveralBrokenTracksInARowTheChannelReadsOnlyTheFirst()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;
		var current = await Playing(server, bot);
		for (var number = 1; number <= 5; number++)
		{
			server.Media.BreakStream($"https://youtu.be/broken{number}", "The video is private.");
			await Queued(server, bot, $"https://youtu.be/broken{number}", $"Broken {number}");
		}
		await Queued(server, bot, Next, "Never Gonna Give You Up");

		using (await bot.Player("skip", new { currentItemId = current }))
			await bot.Has(state => state.Player.Current?.Title == "Never Gonna Give You Up", "at the one that works");
		await connection.FakeAudio.NextPlayed();
		connection.FakeAudio.Start();
		await bot.Plays(PlayerState.Playing);
		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Skipped Broken 1: The video is private."), await connection.NextChat());

		// Once something has played, it is news again, and the next thing that the channel reads.
		server.Media.BreakStream("https://youtu.be/broken6", "The video is private.");
		await Queued(server, bot, "https://youtu.be/broken6", "Broken 6");
		connection.FakeAudio.End();
		await bot.Plays(PlayerState.Idle);
		Assert.Equal("Skipped Broken 6: The video is private.", (await connection.NextChat()).Text);
	}
}
