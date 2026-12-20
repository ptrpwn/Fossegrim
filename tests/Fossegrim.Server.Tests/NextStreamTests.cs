using Fossegrim.Contracts;
using PlayerState = Fossegrim.Contracts.PlayerState;

namespace Fossegrim.Server.Tests;

/// <summary>
/// The stream of the item that plays next is got while the current one plays, so that a skip or the end of the current
/// one does not wait for yt-dlp.
/// </summary>
public sealed class NextStreamTests : PlayerTest
{
	[Fact]
	public async Task NextItemStartsFromTheStreamThatWasGotBefore()
	{
		var (server, bot) = await StartWithBot();
		var first = await Playing(server, bot);
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");
		await Eventually.Until(() => Task.FromResult(server.Media.Streamed.Count(track => track.Link == Next) == 1));

		using (await bot.Player("skip", new { currentItemId = first }))
			await server.Voice.Connection.FakeAudio.NextPlayed();

		Assert.Equal(next, (await bot.State()).Player.Current?.Id);
		Assert.Single(server.Media.Streamed, track => track.Link == Next);
	}

	[Fact]
	public async Task NothingIsGotAheadWhileTheCurrentItemIsPaused()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		using (await bot.Player("pause"))
		{
		}

		await Queued(server, bot, Next, "Never Gonna Give You Up");

		Assert.DoesNotContain(server.Media.Streamed, track => track.Link == Next);
	}

	[Fact]
	public async Task StreamOfAnItemThatNoLongerComesNextIsGivenUp()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		var held = server.Media.HoldStream(Next);
		var next = await Queued(server, bot, Next, "Never Gonna Give You Up");
		await held.Asked;

		using (await bot.Remove(next))
			await held.GivenUp;
	}

	/// <summary>Measuring takes a second or two, which nobody has to wait for between two tracks.</summary>
	[Fact]
	public async Task NextItemIsMeasuredWhileTheCurrentOnePlays()
	{
		var (server, bot) = await StartWithBot();
		var first = await Playing(server, bot);
		Assert.Equal(-9.5, (await server.Media.NextOpened()).Stream.Loudness);
		server.Media.Loudness = -20;
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		await Eventually.Until(() => Task.FromResult(server.Media.Measured.Count == 2));

		using (await bot.Player("skip", new { currentItemId = first }))
			Assert.Equal(-20, (await server.Media.NextOpened()).Stream.Loudness);

		Assert.Equal(2, server.Media.Measured.Count);
	}

	/// <summary>A link to one track is resolved together with its stream.</summary>
	[Theory]
	[InlineData("now")]
	[InlineData("next")]
	public async Task StreamThatCameWithTheTrackIsMeasuredToo(string placement)
	{
		var (server, bot) = await StartWithBot();
		var first = await Playing(server, bot);
		await server.Media.NextOpened();
		server.Media.GivesStreams = true;
		server.Media.Loudness = -20;
		server.Media.Add(Next, "Never Gonna Give You Up", TimeSpan.FromSeconds(213));

		using (await bot.Enqueue(Next, placement))
			await Eventually.Until(() => Task.FromResult(server.Media.Measured.Count == 2));
		if (placement == "next")
			using (await bot.Player("skip", new { currentItemId = first }))
			{
			}

		Assert.Equal(-20, (await server.Media.NextOpened()).Stream.Loudness);
		Assert.Equal((1, 2), (server.Media.Streamed.Count, server.Media.Measured.Count));
	}

	/// <summary>It would never end.</summary>
	[Fact]
	public async Task LiveStreamIsNotMeasured()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Next, "Live from the zoo", duration: null);
		await ConnectSuccessfully(server, bot);

		using (await bot.Enqueue(Next))
			Assert.Null((await server.Media.NextOpened()).Stream.Loudness);

		Assert.Empty(server.Media.Measured);
	}

	/// <summary>However often it is read, a track is as loud as before.</summary>
	[Fact]
	public async Task SeekingDoesNotMeasureAgain()
	{
		var (server, bot) = await StartWithBot();
		await Playing(server, bot);
		await server.Media.NextOpened();

		server.Voice.Connection.Say("!seek 10");

		var opened = await server.Media.NextOpened();
		Assert.Equal((TimeSpan.FromSeconds(10), -9.5), (opened.Start, opened.Stream.Loudness));
		Assert.Single(server.Media.Measured);
	}

	[Fact]
	public async Task StreamThatGotTooOldIsGotAgain()
	{
		var (server, bot) = await StartWithBot();
		var first = await Playing(server, bot);
		await Queued(server, bot, Next, "Never Gonna Give You Up");
		await Eventually.Until(() => Task.FromResult(server.Media.Streamed.Count(track => track.Link == Next) == 1));

		Clock.Advance(TimeSpan.FromHours(1));
		server.Voice.Connection.FakeAudio.Progress(TimeSpan.FromSeconds(1));

		await Eventually.Until(() => Task.FromResult(server.Media.Streamed.Count(track => track.Link == Next) == 2));
		using (await bot.Player("skip", new { currentItemId = first }))
			await server.Voice.Connection.FakeAudio.NextPlayed();
		Assert.Equal(2, server.Media.Streamed.Count(track => track.Link == Next));
		await bot.Plays(PlayerState.Starting);
	}
}
