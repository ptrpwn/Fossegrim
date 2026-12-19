using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;
using Fossegrim.Server.Chat;

namespace Fossegrim.Server.Tests;

/// <summary>The resources of the chat texts: complete in both languages.</summary>
public sealed class ChatTextsTests
{
	private static readonly TrackInfo Zoo = new("youtube", "https://www.youtube.com/watch?v=jNQXAC9IVRw", "Me at the zoo",
		TimeSpan.FromSeconds(19));

	private static readonly QueueItem Item = new(Guid.NewGuid(), Zoo.Link, new RequestedBy("alice-unique-id=", "Alice"), Zoo);

	private static readonly string LongTitle = new('x', 400);

	private static readonly QueueItem LongItem = Item with { Track = Zoo with { Title = LongTitle } };

	private static readonly IReadOnlyList<string> UsageKeys =
		[.. ChatTexts.Keys(Language.English).Where(key => key.StartsWith("Usage.", StringComparison.Ordinal)).Select(key => key["Usage.".Length..])];

	/// <summary>Each kind of notice, and each reason and problem it can carry.</summary>
	private static readonly ChatNotice[] Notices =
	[
		new ChatNotice.Added(Zoo, 3),
		new ChatNotice.Added(Zoo with { Duration = null }, 1),
		new ChatNotice.PlaylistAdded(12, 100),
		new ChatNotice.NowPlaying(Zoo, "Alice"),
		.. Enum.GetValues<Refusal>().Select(reason => new ChatNotice.Refused(reason)),
		.. Enum.GetValues<MediaProblem>().Select(problem => new ChatNotice.NotFound(Zoo.Link, new MediaFailure(problem, "Private video"))),
		.. Enum.GetValues<MediaProblem>().Select(problem => new ChatNotice.TrackFailed(Zoo, new MediaFailure(problem, "Private video"))),
		new ChatNotice.Current(new PlayerView(PlayerState.Idle, null, 50)),
		new ChatNotice.Current(new PlayerView(PlayerState.Playing, Item, 50)),
		new ChatNotice.Current(new PlayerView(PlayerState.Paused, Item with { Track = Zoo with { Duration = null } }, 50)),
		new ChatNotice.Playlist(new PlaybackView(new PlayerView(PlayerState.Idle, null, 50), []), 1),
		new ChatNotice.Playlist(new PlaybackView(new PlayerView(PlayerState.Playing, Item, 50), []), 1),
		new ChatNotice.Playlist(new PlaybackView(new PlayerView(PlayerState.Idle, null, 50), [Item, Item with { Track = null }]), 1),
		.. Enum.GetValues<RepeatMode>().Select(mode => new ChatNotice.Playlist(new PlaybackView(
			new PlayerView(PlayerState.Paused, LongItem, 50) { Repeat = mode }, [.. Enumerable.Repeat(LongItem, 25)]), 2)),
		new ChatNotice.History([]),
		new ChatNotice.History([.. Enumerable.Repeat(new HistoryEntry(LongTitle, Zoo.Link, "Alice", DateTimeOffset.UnixEpoch), 10)]),
		new ChatNotice.Found([Zoo, Zoo with { Title = LongTitle }, Zoo with { Duration = null }]),
		new ChatNotice.PlaysNow(Zoo),
		new ChatNotice.Help(),
		.. UsageKeys.Select(command => new ChatNotice.Usage(command)),
		new ChatNotice.Moved(Item, 2),
		new ChatNotice.Shuffled(3),
		new ChatNotice.Cleared(3),
		.. Enum.GetValues<RepeatMode>().Select(mode => new ChatNotice.Repeating(mode)),
		new ChatNotice.WentTo(TimeSpan.FromSeconds(90)),
		new ChatNotice.AlreadyHere(),
		new ChatNotice.Paused(),
		new ChatNotice.Resumed(),
		new ChatNotice.Stopped(),
		new ChatNotice.VolumeSet(30),
		new ChatNotice.Removed(Item),
		new ChatNotice.Skipped([Item]),
		new ChatNotice.Skipped([Item, Item]),
		new ChatNotice.CurrentTrack(new PlayerView(PlayerState.Idle, null, 50)),
		new ChatNotice.CurrentTrack(new PlayerView(PlayerState.Playing, LongItem, 50) { Artist = LongTitle }),
		new ChatNotice.Status(new BotStatus(new BotConnection(ConnectionState.Connected, ChannelProblem: "No."), TimeSpan.FromMilliseconds(20),
			new PlaybackView(new PlayerView(PlayerState.Playing, LongItem, 50) { Artist = LongTitle },
				[.. Enumerable.Repeat(LongItem with { Track = LongItem.Track! with { Artist = LongTitle } }, 25)])),
			"1.2.0", TimeSpan.FromDays(400), TimeSpan.FromHours(30)),
		.. Enum.GetValues<RepeatMode>().Select(mode => new ChatNotice.Status(new BotStatus(new BotConnection(ConnectionState.Stopped), null,
			new PlaybackView(new PlayerView(PlayerState.Idle, null, 50) { Repeat = mode }, [])), "1.2.0", TimeSpan.Zero, null)),
	];

	[Fact]
	public void EveryKeyExistsInBothLanguages()
	{
		var english = ChatTexts.Keys(Language.English);
		var german = ChatTexts.Keys(Language.German);

		Assert.NotEmpty(english);
		Assert.Equal(english.Order(), german.Order());
	}

	[Fact]
	public void SamplesCoverEveryKindOfNotice()
	{
		var kinds = typeof(ChatNotice).GetNestedTypes().Where(type => type.IsSubclassOf(typeof(ChatNotice)));

		Assert.Equal(kinds.Select(kind => kind.Name).Order(), Notices.Select(notice => notice.GetType().Name).Distinct().Order());
	}

	[Theory]
	[InlineData(Language.English)]
	[InlineData(Language.German)]
	public void EveryNoticeHasItsWordsInEachLanguage(Language language)
	{
		var texts = new ChatTexts();

		Assert.All(Notices, notice =>
		{
			var text = texts.Format(notice, language);
			Assert.InRange(text.Length, 1, ChatTexts.MaxLength);
			Assert.DoesNotContain("{", text);
		});
	}

	/// <summary>Refusals that only the web interface gets, never a chat command; they share one text.</summary>
	private static readonly Refusal[] OnlyInTheWebInterface =
	[
		Refusal.BotNotFound, Refusal.InvalidServerAddress, Refusal.InvalidNickname, Refusal.InvalidChannel,
		Refusal.InvalidPassword, Refusal.InvalidIdentity, Refusal.InvalidPlaylistLimit, Refusal.InvalidToolPath,
		Refusal.InvalidChatRoles,
	];

	[Theory]
	[InlineData(Language.English)]
	[InlineData(Language.German)]
	public void EveryRefusalOfAChatCommandHasWordsOfItsOwn(Language language)
	{
		var texts = new ChatTexts();
		var other = texts.Format(new ChatNotice.Refused(Refusal.InvalidIdentity), language);

		Assert.All(Enum.GetValues<Refusal>().Except(OnlyInTheWebInterface), reason =>
			Assert.NotEqual(other, texts.Format(new ChatNotice.Refused(reason), language)));
		Assert.All(OnlyInTheWebInterface, reason => Assert.Equal(other, texts.Format(new ChatNotice.Refused(reason), language)));
	}

	/// <summary>Help for a command, and what it says when it is used wrongly, needs a text for each command there is.</summary>
	[Fact]
	public void EveryCommandHasItsUsage() => Assert.Equal(ChatCommands.All.Order(), UsageKeys.Order());

	[Fact]
	public void GermanIsWrittenInGerman()
	{
		var texts = new ChatTexts();

		Assert.Equal("Hinzugefügt: Me at the zoo (0:\u206019), Nummer 3 in der Playlist", texts.Format(new ChatNotice.Added(Zoo, 3), Language.German));
		Assert.Equal("Das darfst du nicht.", texts.Format(new ChatNotice.Refused(Refusal.Forbidden), Language.German));
		Assert.Equal(
			"Me at the zoo übersprungen: Der Stream ist abgebrochen.",
			texts.Format(new ChatNotice.TrackFailed(Zoo, new MediaFailure(MediaProblem.StreamBroke, "The stream broke off.")), Language.German));
		Assert.Equal(
			"Gerade läuft nichts.\nDanach (1):\n1. Me at the zoo (0:\u206019), gewünscht von Alice",
			texts.Format(new ChatNotice.Playlist(new PlaybackView(new PlayerView(PlayerState.Idle, null, 50), [Item]), 1), Language.German));
	}

	[Fact]
	public void StatusIsAlsoWrittenInGerman()
	{
		var player = new PlayerView(PlayerState.Paused, Item with { Track = Zoo with { Duration = null } }, 50)
		{
			Position = TimeSpan.FromSeconds(12),
			Artist = "jawed",
		};
		var status = new ChatNotice.Status(
			new BotStatus(new BotConnection(ConnectionState.Connected, ChannelProblem: "The channel does not exist."), null, new PlaybackView(player, [])),
			"1.2.0", new TimeSpan(2, 3, 4, 5), TimeSpan.FromSeconds(59));

		Assert.Equal(
			"Fossegrim 1.2.0, läuft seit 2 d 3 h\n"
			+ "Verbunden seit 59 s\n"
			+ "Nicht in meinem eigenen Channel: Ich kam nicht hinein.\n"
			+ "Pausiert: jawed - Me at the zoo (0:\u206012), gewünscht von Alice\n"
			+ "Playlist: nichts mehr\n"
			+ "Lautstärke: 50. Wiederholen: aus.",
			new ChatTexts().Format(status, Language.German));
	}

	[Theory]
	[InlineData(19, "0:⁠19")]
	[InlineData(185, "3:⁠05")]
	[InlineData(11156, "3:⁠05:⁠56")]
	public void DurationsKeepTheClientFromMakingEmoticonsOfThem(int seconds, string written)
	{
		var texts = new ChatTexts();
		var track = Zoo with { Duration = TimeSpan.FromSeconds(seconds) };

		var text = texts.Format(new ChatNotice.Added(track, 1), Language.English);

		Assert.Equal($"Added: Me at the zoo ({written}), number 1 in the playlist", text);
		Assert.DoesNotContain(":0", text, StringComparison.Ordinal);
	}

	[Fact]
	public void WordsOfTheSourceAreShownAsTheySaidThem()
	{
		var texts = new ChatTexts();

		Assert.Equal(
			$"{Zoo.Link} kann ich nicht abspielen: Private video",
			texts.Format(new ChatNotice.NotFound(Zoo.Link, new MediaFailure(MediaProblem.Unavailable, "Private video")), Language.German));
	}
}
