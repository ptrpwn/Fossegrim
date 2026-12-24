using System.Globalization;
using System.Resources;

namespace Fossegrim.Server.Events;

/// <summary>The English texts of the notifications, from <c>NotificationTexts.resx</c>.</summary>
internal static class NotificationTexts
{
	private static readonly ResourceManager Resources = new(typeof(NotificationTexts).FullName!, typeof(NotificationTexts).Assembly);

	/// <param name="name">The title, or the link while it is not known.</param>
	/// <param name="reason">Why, in English.</param>
	public static string TrackSkipped(string name, string reason) => Text(nameof(TrackSkipped), name, reason);

	/// <param name="reason">Why the last track could not be played, in English.</param>
	public static string PlaybackStopped(string reason) => Text(nameof(PlaybackStopped), reason);

	/// <param name="link">The link or search term.</param>
	/// <param name="reason">Why, in English.</param>
	public static string NotFound(string link, string reason) => Text(nameof(NotFound), link, reason);

	/// <param name="updating">Whether the server looks for a newer yt-dlp by itself.</param>
	public static string YtDlpTooOld(bool updating) => Text(updating ? "YtDlpTooOldUpdating" : nameof(YtDlpTooOld));

	private static string Text(string key, params object[] arguments) => string.Format(CultureInfo.InvariantCulture,
		Resources.GetString(key, CultureInfo.InvariantCulture)
			?? throw new InvalidOperationException($"The notification text {key} is missing."),
		arguments);
}
