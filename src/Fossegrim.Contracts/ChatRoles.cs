using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>
/// Who may control a bot in TeamSpeak chat: body and answer of <c>GET</c> and <c>PUT /api/v1/bots/{id}/roles</c>.
/// A <c>PUT</c> replaces all of it; lists that are left out are empty. Takes effect with the next chat message.
/// TeamSpeak users are DJs or Listeners; DJs may control the music, Listeners may ask what plays, add to the queue and
/// skip or remove what they asked for. Nicknames do not count.
/// </summary>
/// <param name="Mode">Who is a DJ.</param>
/// <param name="DjGroups">
/// In mode <see cref="ChatControlMode.Selected"/>, the IDs of the server groups whose members are DJs, as
/// <c>GET /api/v1/bots/{id}/server-groups</c> shows them.
/// </param>
/// <param name="DjUsers">In mode <see cref="ChatControlMode.Selected"/>, the unique IDs of the TeamSpeak users who are DJs.</param>
/// <param name="ChannelOnly">
/// Whether only users in the channel of the bot may do more than ask what plays (<c>!np</c>, <c>!this</c>, <c>!status</c>, <c>!playlist</c>, <c>!history</c>, <c>!help</c>)
/// or call it into their channel (<c>!come</c>).
/// </param>
/// <param name="ListenersMayPlay">Whether Listeners may add to the queue with <c>!add</c>.</param>
public sealed record ChatRoles(
	[property: JsonRequired] ChatControlMode Mode,
	IReadOnlyList<string>? DjGroups,
	IReadOnlyList<string>? DjUsers,
	[property: JsonRequired] bool ChannelOnly,
	[property: JsonRequired] bool ListenersMayPlay);

/// <summary>Who may control a bot in chat. Only the names; .NET's converter for enums would also take numbers.</summary>
[JsonConverter(typeof(ChatControlModeConverter))]
public enum ChatControlMode
{
	/// <summary>Every TeamSpeak user is a DJ.</summary>
	Everyone,

	/// <summary>The members of the DJ groups and the DJ users are DJs; everyone else is a Listener.</summary>
	Selected,

	/// <summary>Only the web interface controls the bot. In chat, only the commands that show something work.</summary>
	Nobody,
}

public sealed class ChatControlModeConverter : JsonConverter<ChatControlMode>
{
	public override ChatControlMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
		reader.TokenType == JsonTokenType.String ? reader.GetString() switch
		{
			"everyone" => ChatControlMode.Everyone,
			"selected" => ChatControlMode.Selected,
			"nobody" => ChatControlMode.Nobody,
			_ => throw new JsonException("Unknown mode of chat control."),
		} : throw new JsonException("Unknown mode of chat control.");

	public override void Write(Utf8JsonWriter writer, ChatControlMode value, JsonSerializerOptions options) =>
		writer.WriteStringValue(value.ToString().ToLowerInvariant());
}

/// <summary>One entry of <c>GET /api/v1/bots/{id}/server-groups</c>: a server group users of the TeamSpeak server can be in.</summary>
public sealed record ServerGroup(string Id, string Name);

/// <summary>
/// One entry of <c>GET /api/v1/bots/{id}/online-users</c>: a user who is on the TeamSpeak server now, to make a DJ.
/// </summary>
/// <param name="UniqueId">What <see cref="ChatRoles.DjUsers"/> takes.</param>
public sealed record OnlineUser(string UniqueId, string Nickname);
