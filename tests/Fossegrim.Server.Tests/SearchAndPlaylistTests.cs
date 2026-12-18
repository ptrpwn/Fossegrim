using System.Net;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using QueueItem = Fossegrim.Contracts.QueueItem;

namespace Fossegrim.Server.Tests;

/// <summary>Music without a link: the first result of a search. And whole playlists, up to the limit of the owner.</summary>
public sealed class SearchAndPlaylistTests : BotTest
{
	private const string Zoo = "https://www.youtube.com/watch?v=jNQXAC9IVRw";
	private const string Album = "https://www.youtube.com/playlist?list=PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI";

	private static readonly TimeSpan ZooLength = TimeSpan.FromSeconds(19);

	[Fact]
	public async Task SearchTermFromTheApiEnqueuesTheFirstResult()
	{
		var (server, bot) = await StartWithBot();
		server.Media.AddSearch("me at the zoo", Zoo, "Me at the zoo", ZooLength);

		using var response = await bot.Enqueue("me at the zoo");

		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		var itemId = (await response.Read<EnqueueResponse>()).ItemId;
		var state = await bot.Has(state => state.Queue is [{ State: QueueItemState.Ready }], "with the result resolved");
		Assert.Equal([new QueueItem(itemId, "me at the zoo", "Me at the zoo", ZooLength, "Web", QueueItemState.Ready)], state.Queue);
		Assert.Equal([("me at the zoo", 1)], server.Media.Resolutions);
	}

	[Fact]
	public async Task SearchTermFromChatEnqueuesTheFirstResult()
	{
		var (server, bot) = await StartWithBot();
		server.Media.AddSearch("me at the zoo", Zoo, "Me at the zoo", ZooLength);
		var connection = server.Voice.Connection;

		connection.Say("!add   me at the zoo ");

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "Added: Me at the zoo (0:\u206019), number 1 in the playlist"), await connection.NextChat());
		Assert.Equal("Me at the zoo", Assert.Single(await bot.Queue()).Title);
	}

	[Theory]
	[InlineData("--exec=rm -rf /")]
	[InlineData("javascript:alert(1)")]
	[InlineData("www.youtube.com/watch?v=jNQXAC9IVRw")]
	public async Task QueryThatIsNoLinkIsOnlySearchedFor(string query)
	{
		var (server, bot) = await StartWithBot();

		using var response = await bot.Enqueue(query);

		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
		await bot.Has(state => state.Queue.Count == 0, "with nothing found");
		Assert.Equal([(query, 1)], server.Media.Resolutions);
	}

	[Fact]
	public async Task SearchWithoutResultIsToldToTheRequesterPrivately()
	{
		var (server, bot) = await StartWithBot();
		var connection = server.Voice.Connection;

		connection.Say("!play qzxjvkqwpz");

		Assert.Equal(new SentChat(new ChatTarget.User("7"), "Cannot play qzxjvkqwpz: This video is unavailable."),
			await connection.NextChat());
		await bot.Has(state => state.Queue.Count == 0, "with an empty queue");
	}

	[Fact]
	public async Task PlaylistFromTheApiAddsItsTracksInPlaceOfTheLink()
	{
		var (server, bot) = await StartWithBot();
		var tracks = AddAlbum(server, 3);

		using var response = await bot.Enqueue(Album);

		var itemId = (await response.Read<EnqueueResponse>()).ItemId;
		var state = await bot.Has(state => state.Queue.Count == 3, "with the tracks of the playlist");
		Assert.Equal(tracks.Select(track => (track.Link, track.Title, QueueItemState.Ready, "Web")),
			state.Queue.Select(item => (item.Link, item.Title!, item.State, item.RequestedBy)));
		Assert.Equal(itemId, state.Queue[0].Id);
		Assert.Equal(3, state.Queue.Select(item => item.Id).Distinct().Count());
		Assert.Equal([(Album, 100)], server.Media.Resolutions);
	}

	[Fact]
	public async Task PlaylistInTheChannelIsConfirmedInTheChannel()
	{
		var (server, _) = await StartWithBot();
		AddAlbum(server, 3);
		var connection = server.Voice.Connection;

		connection.Say($"!play {Album}");

		Assert.Equal(new SentChat(ChatTarget.Channel.Instance, "3 tracks added (max. 100)"), await connection.NextChat());
	}

	[Fact]
	public async Task PrivatePlaylistIsConfirmedPrivately()
	{
		var (server, _) = await StartWithBot();
		AddAlbum(server, 3);
		var connection = server.Voice.Connection;

		connection.Say($"!play {Album}", isPrivate: true);

		Assert.Equal(new SentChat(new ChatTarget.User("7"), "3 tracks added (max. 100)"), await connection.NextChat());
	}

	[Fact]
	public async Task PlaylistAddsNoMoreThanTheLimitOfTheOwner()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);
		var tracks = AddAlbum(server, 3);
		using var changed = await owner.Put("/api/v1/server/settings", new { playlists = new { limit = 2 } });
		Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
		var connection = server.Voice.Connection;

		connection.Say($"!play {Album}");

		Assert.Equal("2 tracks added (max. 2)", (await connection.NextChat()).Text);
		Assert.Equal(tracks.Take(2).Select(track => track.Link), (await bot.Queue()).Select(item => item.Link));
		Assert.Equal([(Album, 2)], server.Media.Resolutions);
	}

	[Fact]
	public async Task OnePlayingTrackAndAPlaylistBehindIt()
	{
		var (server, bot) = await StartWithBot();
		server.Media.Add(Zoo, "Me at the zoo", ZooLength);
		var tracks = AddAlbum(server, 2);
		await ConnectSuccessfully(server, bot);
		using (await bot.Enqueue(Zoo))
			await server.Voice.Connection.FakeAudio.NextPlayed();

		using (await bot.Enqueue(Album))
		{
			var state = await bot.Has(state => state.Queue.Count == 2 && state.Queue.All(item => item.State == QueueItemState.Ready),
				"with the playlist behind the current item");
			Assert.Equal(Zoo, state.Player.Current?.Link);
			Assert.Equal(tracks.Select(track => track.Link), state.Queue.Select(item => item.Link));
		}
	}

	private static TrackInfo[] AddAlbum(InMemoryServer server, int count)
	{
		var tracks = Enumerable.Range(1, count)
			.Select(number => server.Media.Track($"https://www.youtube.com/watch?v=track{number:D6}", $"Track {number}", TimeSpan.FromMinutes(3)))
			.ToArray();
		server.Media.AddPlaylist(Album, tracks);
		return tracks;
	}
}
