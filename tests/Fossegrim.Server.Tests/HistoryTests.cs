using Fossegrim.Contracts;
using Fossegrim.Core.Media;

namespace Fossegrim.Server.Tests;

/// <summary>The tracks a bot played last.</summary>
public sealed class HistoryTests : PlayerTest
{
	[Fact]
	public async Task PlayedTracksAreKeptNewestFirstWithTitleLinkRequesterAndTime()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		await Playing(server, bot);
		var firstPlayed = Clock.GetUtcNow();
		audio.End();
		Assert.Equal("", await server.Voice.Connection.NextDescription());
		Clock.Advance(TimeSpan.FromMinutes(1));

		await Playing(server, bot, Next, "Never Gonna Give You Up");

		Assert.Equal(
			[
				new HistoryEntry("Never Gonna Give You Up", Next, "Web", Clock.GetUtcNow()),
				new HistoryEntry("Me at the zoo", Zoo, "Web", firstPlayed),
			],
			await bot.History());
	}

	[Fact]
	public async Task TrackThatGoesOnAfterABreakIsKeptOnce()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		await Playing(server, bot);

		audio.End(TrackEndReason.Error);
		await audio.NextPlayed();
		audio.Start();

		await bot.Has(state => state.Player.State == PlayerState.Playing, "playing again");
		Assert.Single(await bot.History());
	}

	[Fact]
	public async Task OnlyTheLast100AreKeptAlsoAcrossARestart()
	{
		var (server, bot) = await StartWithBot();
		var audio = server.Voice.Connection.FakeAudio;
		for (var i = 1; i <= 101; i++)
		{
			await Playing(server, bot, $"https://youtu.be/track{i:000}", $"Track {i}");
			audio.End();
			Assert.Equal("", await server.Voice.Connection.NextDescription());
		}
		await server.DisposeAsync();

		var history = await bot.On(StartServer()).History();

		Assert.Equal(Enumerable.Range(2, 100).Reverse().Select(i => $"Track {i}"), history.Select(entry => entry.Title));
	}
}
