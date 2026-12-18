using Fossegrim.Core.Bots;

namespace Fossegrim.Server.Tests;

/// <summary>The language the bots write in chat, as the Owner chooses it.</summary>
public sealed class ChatLanguageTests : PlayerTest
{
	private static readonly ChatTarget Alice = new ChatTarget.User("7");

	[Fact]
	public async Task ChangedLanguageAppliesToTheNextMessage()
	{
		var server = StartServer();
		using var owner = server.CreateSignedInClient();
		var bot = await BotClient.Create(server, owner, Settings);
		var connection = server.Voice.Connection;
		await ConnectSuccessfully(server, bot);

		await Language(owner, "de");
		connection.Say("!skip");
		Assert.Equal(new SentChat(Alice, "Die Playlist ist leer. Füg was hinzu: !add <Link oder Suche>"), await connection.NextChat());

		await Language(owner, "en");
		connection.Say("!skip");
		Assert.Equal(new SentChat(Alice, "The playlist is empty. Add something: !add <link or search>"), await connection.NextChat());
	}

	private static async Task Language(HttpClient owner, string code) =>
		(await owner.Put("/api/v1/server/settings", new { language = new { code } })).EnsureSuccessStatusCode();
}
