namespace Fossegrim.Core.Bots;

/// <summary>Who may control a bot in chat, and what TeamSpeak users may do there.</summary>
/// <param name="DjGroups">In mode <see cref="ChatControl.Selected"/>: the server groups whose members are DJs, by ID.</param>
/// <param name="DjUsers">In mode <see cref="ChatControl.Selected"/>: the users who are DJs, by unique ID.</param>
/// <param name="ChannelOnly">Whether only users in the channel of the bot may do more than ask what plays.</param>
/// <param name="ListenersMayPlay">Whether Listeners may add to the queue.</param>
public sealed record ChatRoles(
	ChatControl Mode,
	IReadOnlyList<string> DjGroups,
	IReadOnlyList<string> DjUsers,
	bool ChannelOnly,
	bool ListenersMayPlay)
{
	/// <summary>How many groups and how many users may be DJs each.</summary>
	public const int MaxEntries = 500;

	/// <summary>How long the ID of a group or user may be.</summary>
	public const int MaxEntryLength = 100;

	/// <summary>For a server among friends: everyone in the channel of the bot controls it.</summary>
	public static ChatRoles Default { get; } = new(ChatControl.Everyone, [], [], ChannelOnly: true, ListenersMayPlay: true);

	/// <summary>The roles as they are kept: each entry once and without spaces around it; or why they are refused.</summary>
	internal Result<ChatRoles> Validated()
	{
		if (!Enum.IsDefined(Mode) || Cleaned(DjGroups) is not { } groups || Cleaned(DjUsers) is not { } users)
			return Refusal.InvalidChatRoles;
		return this with { DjGroups = groups, DjUsers = users };
	}

	/// <summary>Who a chat message comes from, with what the roles allow the sender.</summary>
	internal Requester RequesterOf(ChatSender sender)
	{
		var isDj = Mode switch
		{
			ChatControl.Everyone => true,
			ChatControl.Selected => DjUsers.Contains(sender.UniqueId, StringComparer.Ordinal)
				|| sender.ServerGroups.Any(group => DjGroups.Contains(group, StringComparer.Ordinal)),
			_ => false,
		};
		return new Requester(sender.UniqueId, sender.Nickname, isDj ? RequesterRole.DJ : RequesterRole.Listener)
		{
			Restriction = Mode == ChatControl.Nobody ? Refusal.ChatControlOff
				: ChannelOnly && !sender.InChannelOfBot ? Refusal.NotInChannel
				: null,
		};
	}

	/// <param name="entries">As someone sent them, so that also a <c>null</c> can be among them.</param>
	private static List<string>? Cleaned(IReadOnlyList<string?> entries)
	{
		var cleaned = entries.Select(entry => entry?.Trim() ?? "").Distinct(StringComparer.Ordinal).ToList();
		return cleaned.Count <= MaxEntries
			&& cleaned.TrueForAll(entry => entry.Length is > 0 and <= MaxEntryLength
				&& !entry.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
			? cleaned
			: null;
	}
}

/// <summary>Who is a DJ in chat; everyone else is a Listener.</summary>
public enum ChatControl
{
	/// <summary>Every TeamSpeak user.</summary>
	Everyone,

	/// <summary>The members of the DJ groups and the DJ users.</summary>
	Selected,

	/// <summary>Nobody: in chat, users may only ask what plays.</summary>
	Nobody,
}
