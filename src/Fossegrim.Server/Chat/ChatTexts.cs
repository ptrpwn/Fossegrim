using System.Collections;
using System.Globalization;
using System.Resources;
using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Media;
using Fossegrim.Core.Settings;

namespace Fossegrim.Server.Chat;

/// <summary>
/// The words of what the bots write in chat, from <c>Texts/English.resx</c> and <c>Texts/German.resx</c>.
/// Long answers are made to fit into one message.
/// </summary>
internal sealed class ChatTexts : IChatTexts
{
	/// <summary>The most TeamSpeak takes in one chat message.</summary>
	public const int MaxLength = 1024;

	/// <summary>
	/// Each language is a neutral resource of its own, so that no culture has to exist on the machine and both stay in the
	/// main assembly.
	/// </summary>
	private static readonly IReadOnlyDictionary<Language, ResourceManager> Resources = Enum.GetValues<Language>()
		.ToDictionary(language => language, language => new ResourceManager(
			$"{typeof(ChatTexts).Namespace}.Texts.{language}", typeof(ChatTexts).Assembly));

	/// <summary>The keys of the texts in a language.</summary>
	internal static IReadOnlySet<string> Keys(Language language) =>
		Resources[language].GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
			.Cast<DictionaryEntry>()
			.Select(entry => (string)entry.Key)
			.ToHashSet();

	public string Format(ChatNotice notice, Language language) => new Writer(Resources[language]).Format(notice);

	/// <summary>The texts of one language.</summary>
	private readonly struct Writer(ResourceManager texts)
	{
		public string Format(ChatNotice notice) => notice switch
		{
			ChatNotice.Added(var track, var position) => track.Duration is { } duration
				? Text("Added", track.Title, Duration(duration), position)
				: Text("AddedWithoutDuration", track.Title, position),
			ChatNotice.PlaysNow(var track) => Text("PlaysNow", Line(track, int.MaxValue)),
			ChatNotice.PlaylistAdded(var count, var limit) => Text("PlaylistAdded", count, limit),
			ChatNotice.NowPlaying(var track, var requestedBy) => Text("NowPlaying", track.Title, requestedBy),
			ChatNotice.Refused(var reason) => Format(reason),
			ChatNotice.NotFound(var link, var failure) => Text("NotFound", link, Format(failure)),
			ChatNotice.TrackFailed(var track, var failure) => Text("TrackFailed", track.Title, Format(failure)),
			ChatNotice.Current(var player) => Format(player),
			// The markup keeps the bracket after the link out of it.
			ChatNotice.CurrentTrack({ Current: { } item } player) => $"{FullName(player)} ([URL]{item.Track?.Link ?? item.Link}[/URL])",
			ChatNotice.CurrentTrack => Text("NothingPlaying"),
			ChatNotice.Status status => Format(status),
			ChatNotice.Playlist(var view, var page) => Format(view, page),
			ChatNotice.History(var last) => Format(last),
			ChatNotice.Found(var tracks) =>
				Fitting(tracks, track => track.Title, (track, title) => Line(track with { Title = title }, int.MaxValue), Text("Found")),
			ChatNotice.Help => Text("Help"),
			ChatNotice.Usage(var command) => Text($"Usage.{command}"),
			ChatNotice.AlreadyHere => Text("AlreadyHere"),
			ChatNotice.Paused => Text("Paused"),
			ChatNotice.Resumed => Text("Resumed"),
			ChatNotice.Stopped => Text("Stopped"),
			ChatNotice.VolumeSet(var volume) => Text("VolumeSet", volume),
			ChatNotice.Removed(var item) => Text("Removed", NameOf(item)),
			ChatNotice.Skipped([var item]) => Text("Skipped", NameOf(item)),
			ChatNotice.Skipped(var items) => Text("SkippedMany", items.Count),
			ChatNotice.Moved(var item, var position) => Text("Moved", NameOf(item), position),
			ChatNotice.Shuffled => Text("Shuffled"),
			ChatNotice.Cleared => Text("Cleared"),
			ChatNotice.Repeating(var mode) => Text($"Repeat.{mode}"),
			ChatNotice.WentTo(var position) => Text("WentTo", Duration(position)),
			_ => throw new ArgumentOutOfRangeException(nameof(notice), notice, null),
		};

		/// <summary>
		/// The text <c>Refusal.&lt;name&gt;</c>; one text for both kinds of a busy bot, and <c>Refusal.Other</c> for refusals
		/// that only the web interface gets. Each may name the highest volume.
		/// </summary>
		private string Format(Refusal reason)
		{
			var name = reason is Refusal.MailboxFull or Refusal.NoAnswer ? "Busy" : reason.ToString();
			return Text(texts.GetString($"Refusal.{name}", CultureInfo.InvariantCulture) is null ? "Refusal.Other" : $"Refusal.{name}",
				PlayerView.MaxVolume);
		}

		/// <summary>The detail is English; only of <see cref="MediaProblem.Unavailable"/> it is shown, as the source's own words.</summary>
		private string Format(MediaFailure failure) => Text($"Problem.{failure.Problem}", failure.Detail);

		private string Format(PlayerView player) => player switch
		{
			{ Current: null } => Text("NothingPlaying"),
			{ State: PlayerState.Paused, Current: var item } => Text("PausedAt", Line(item, int.MaxValue), item.Track?.Link ?? item.Link),
			{ Current: var item } => Text("Playing", Line(item, int.MaxValue), item.Track?.Link ?? item.Link),
		};

		/// <summary>The server, the connection, what plays, the first of what follows, and how it is played.</summary>
		private string Format(ChatNotice.Status status)
		{
			var (connection, ping, (player, queue)) = status.Bot;
			List<string> lines = [Text("Status.Server", status.Version, Span(status.Running))];
			if (status.Connected is { } connected)
				lines.Add(ping is { } measured
					? Text("Status.ConnectedWithPing", Span(connected), Math.Round(measured.TotalMilliseconds))
					: Text("Status.Connected", Span(connected)));
			if (connection.ChannelProblem is not null)
				lines.Add(Text("Status.NotInChannel"));
			if (player.Current is not { } item)
				lines.Add(Text("NothingPlaying"));
			else
			{
				var progress = item.Track?.Duration is { } duration
					? Text("Status.Progress", Duration(player.Position), Duration(duration))
					: Duration(player.Position);
				lines.Add(Text(player.State == PlayerState.Paused ? "PausedLine" : "PlayingLine",
					Text("Line", Cut(FullName(player), 150), progress, item.RequestedBy.Name)));
			}
			lines.Add(Text(queue.IsEmpty ? "Status.NothingNext" : "Status.Next"));
			const int shown = 3;
			for (var number = 1; number <= Math.Min(shown, queue.Count); number++)
				lines.Add($"{number}. {Line(queue[number - 1], Cut(FullName(queue[number - 1].Track?.Artist, queue[number - 1]), 80))}");
			if (queue.Count > shown)
				lines.Add(queue.Count == shown + 1 ? Text("Status.OneMore") : Text("Status.More", queue.Count - shown));
			lines.Add($"{Text("VolumeSet", player.Volume)} {Text($"Repeat.{player.Repeat}")}");
			return string.Join('\n', lines);
		}

		/// <summary>What plays, and one page of what follows.</summary>
		private string Format(PlaybackView view, int page)
		{
			var (player, queue) = view;
			if (player.Current is null && queue.IsEmpty)
				return Text("PlaylistEmpty");
			var current = player.Current is { } item
				? Text(player.State == PlayerState.Paused ? "PausedLine" : "PlayingLine", Line(item, 100))
				: Text("NothingPlaying");
			var repeat = player.Repeat == RepeatMode.Off ? "" : "\n" + Text($"Repeat.{player.Repeat}");
			if (queue.IsEmpty)
				return $"{current}\n{Text("NothingNext")}{repeat}";
			const int size = ChatNotice.Playlist.PageSize;
			var last = (queue.Count + size - 1) / size;
			var shown = Math.Clamp(page, 1, last);
			var writer = this;
			return Fitting(
				queue.Skip((shown - 1) * size).Take(size).ToList(), NameOf, (next, title) => writer.Line(next, title),
				$"{current}\n{Text("Next", queue.Count)}",
				(shown < last ? "\n" + Text("NextPage", shown + 1, last) : "") + repeat,
				(shown - 1) * size + 1);
		}

		private string Format(IReadOnlyList<HistoryEntry> last)
		{
			var writer = this;
			return last.Count == 0
				? Text("HistoryEmpty")
				: Fitting(last, entry => entry.Title, (entry, title) => writer.Text("HistoryLine", title, entry.RequestedBy), Text("HistoryHeader"));
		}

		/// <summary>A numbered list between two texts. Titles are cut as far as it takes to fit into one message.</summary>
		private static string Fitting<T>(IReadOnlyList<T> items, Func<T, string> titleOf, Func<T, string, string> line,
			string before, string after = "", int firstNumber = 1)
		{
			var text = List(int.MaxValue);
			return text.Length <= MaxLength ? text : List((MaxLength - List(0).Length) / items.Count);

			string List(int titleLength) => before + string.Concat(items.Select((item, index) =>
				$"\n{firstNumber + index}. {line(item, Cut(titleOf(item), titleLength))}")) + after;
		}

		/// <summary>Title, duration and requester.</summary>
		private string Line(QueueItem item, int titleLength) => Line(item, Cut(NameOf(item), titleLength));

		private string Line(QueueItem item, string title) => item.Track?.Duration is { } duration
			? Text("Line", title, Duration(duration), item.RequestedBy.Name)
			: Text("LineWithoutDuration", title, item.RequestedBy.Name);

		/// <summary>Title and duration.</summary>
		private static string Line(TrackInfo track, int titleLength) => track.Duration is { } duration
			? $"{Cut(track.Title, titleLength)} ({Duration(duration)})"
			: Cut(track.Title, titleLength);

		private string Text(string key, params object[] arguments)
		{
			var text = texts.GetString(key, CultureInfo.InvariantCulture)
				?? throw new InvalidOperationException($"The chat text {key} is missing.");
			return string.Format(CultureInfo.InvariantCulture, text, arguments);
		}
	}

	private static string Cut(string text, int length) =>
		text.Length <= length ? text : length <= 0 ? "" : text[..(length - 1)] + "…";

	/// <summary>Artist and title of what plays. Most titles name the artist already.</summary>
	private static string FullName(PlayerView player) => FullName(player.Artist, player.Current!);

	private static string FullName(string? artist, QueueItem item) => artist is null ? NameOf(item) : $"{artist} - {NameOf(item)}";

	/// <summary>How long something has lasted, in its two largest units.</summary>
	private static string Span(TimeSpan span) => span switch
	{
		{ Days: > 0 } => $"{span.Days} d {span.Hours} h",
		{ Hours: > 0 } => $"{span.Hours} h {span.Minutes} min",
		{ Minutes: > 0 } => $"{span.Minutes} min",
		_ => $"{span.Seconds} s",
	};

	/// <summary>The title, or the link while it is not known.</summary>
	private static string NameOf(QueueItem item) => item.Track?.Title ?? item.Link;

	/// <summary>
	/// An invisible character that keeps what is on both sides of it together. After a colon, it keeps the TeamSpeak
	/// client from reading the colon and the digit after it as an emoticon, such as <c>:0</c> in <c>3:05:56</c>.
	/// </summary>
	internal const char WordJoiner = '⁠';

	/// <summary>3:45, or 1:02:03 from an hour on, with a <see cref="WordJoiner"/> after each colon.</summary>
	private static string Duration(TimeSpan duration) => duration.ToString(
		duration >= TimeSpan.FromHours(1) ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture)
		.Replace(":", $":{WordJoiner}", StringComparison.Ordinal);
}
