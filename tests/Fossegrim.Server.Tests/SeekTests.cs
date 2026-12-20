using System.Net;
using Fossegrim.Contracts;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>The current track goes on at another position.</summary>
public sealed class SeekTests : PlayerTest
{
	[Fact]
	public async Task TrackThatPlaysGoesOnAtThePositionFromTheStreamItPlaysFrom()
	{
		var (server, bot) = await StartWithBot();
		await AnnounceTracks(server);
		var connection = server.Voice.Connection;
		var item = await Playing(server, bot);
		var first = await server.Media.NextOpened();

		using var response = await Seek(bot, item, TimeSpan.FromSeconds(10));

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var player = await response.Read<NowPlaying>();
		Assert.Equal((PlayerState.Starting, TimeSpan.FromSeconds(10)), (player.State, player.Position));
		var opened = await server.Media.NextOpened();
		Assert.Equal(TimeSpan.FromSeconds(10), opened.Start);
		Assert.Equal(first.Stream, opened.Stream);
		Assert.Single(server.Media.Streamed);
		Assert.True(first.IsDisposed);
		Assert.Same(opened, await connection.FakeAudio.NextPlayed());
		connection.FakeAudio.Start();
		connection.FakeAudio.Progress(TimeSpan.FromSeconds(2));
		var state = await bot.Has(state => state.Player.Position == TimeSpan.FromSeconds(12), "at 12 seconds");
		Assert.Equal((PlayerState.Playing, item), (state.Player.State, state.Player.Current?.Id));
		// The track goes on; it does not start again.
		Assert.Single(connection.SentChats);
	}

	[Fact]
	public async Task PausedTrackStaysPausedAndGoesOnFromThereWhenResumed()
	{
		var (server, bot) = await StartWithBot();
		var item = await Playing(server, bot);
		await server.Media.NextOpened();
		using (await bot.Player("pause"))
		{
		}

		using (var response = await Seek(bot, item, TimeSpan.FromSeconds(15)))
			Assert.Equal(HttpStatusCode.OK, response.StatusCode);

		var state = await bot.State();
		Assert.Equal((PlayerState.Paused, TimeSpan.FromSeconds(15)), (state.Player.State, state.Player.Position));
		Assert.Null(server.Voice.Connection.FakeAudio.Current);
		using (await bot.Player("resume"))
			Assert.Equal(TimeSpan.FromSeconds(15), (await server.Media.NextOpened()).Start);
	}

	[Fact]
	public async Task OtherItemThanTheCurrentOneIsRefused()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);

		using var response = await Seek(bot, Guid.NewGuid(), TimeSpan.FromSeconds(5));

		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
	}

	[Theory]
	[InlineData(-1)]
	[InlineData(20)]
	public async Task PositionOutsideTheTrackIsRefused(int seconds)
	{
		var (server, bot) = await StartWithBot();
		var item = await Playing(server, bot);

		using var response = await Seek(bot, item, TimeSpan.FromSeconds(seconds));

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.Equal(1, server.Media.OpenedCount);
	}

	[Fact]
	public async Task TrackOfUnknownLengthHasNoPositionToGoTo()
	{
		var (server, bot) = await StartWithBot();
		await ConnectSuccessfully(server, bot);
		server.Media.Add(Zoo, "Live radio");
		using (var enqueued = await bot.Enqueue(Zoo))
			await server.Voice.Connection.FakeAudio.NextPlayed();
		var item = (await bot.State()).Player.Current!.Id;

		using var response = await Seek(bot, item, TimeSpan.FromSeconds(5));

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
	}

	private static Task<HttpResponseMessage> Seek(BotClient bot, Guid item, TimeSpan position) =>
		bot.Put("player/position", new { currentItemId = item, position });
}
