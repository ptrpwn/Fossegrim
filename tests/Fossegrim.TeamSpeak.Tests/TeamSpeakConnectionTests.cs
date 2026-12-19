using Fossegrim.Core.Bots;
using Microsoft.Extensions.Logging.Abstractions;
using TSLib.Testing;

namespace Fossegrim.TeamSpeak.Tests;

/// <summary>The adapter against a fake server that behaves the way the real ones were seen to.</summary>
public sealed class TeamSpeakConnectionTests : IAsyncDisposable
{
	private static readonly Secret Identity = new TeamSpeakIdentities().Create();

	private readonly FakeTeamSpeakServer server = FakeTeamSpeakServer.Start();
	private readonly IVoiceConnection connection =
		new TeamSpeakConnectionFactory(NullLoggerFactory.Instance, TimeProvider.System).Create();

	public TeamSpeakConnectionTests() => server.Channels =
	[
		new(1, 0, "Default Channel", IsDefault: true),
		new(2, 0, "Music"),
	];

	/// <summary>TeamSpeak 6 puts a client as far along a path as its channels exist.</summary>
	[Fact]
	public async Task BotThatLandsPartWayAlongAMissingPathGoesToTheDefaultChannel()
	{
		server.EntryChannel = 2;

		Assert.Equal("The channel does not exist.", await Connect("Music/Missing"));

		Assert.Contains("cid=1", await server.Received("clientmove", TestContext.Current.CancellationToken));
	}

	/// <summary>TeamSpeak 3 puts a client into the default channel for a path that does not exist.</summary>
	[Fact]
	public async Task BotThatLandsInTheDefaultChannelForAMissingPathStaysThere()
	{
		server.EntryChannel = 1;

		Assert.Equal("The channel does not exist.", await Connect("Music/Missing"));

		Assert.DoesNotContain(server.Commands, command => command.StartsWith("clientmove ", StringComparison.Ordinal));
	}

	/// <summary>
	/// The bot tries to join while it is still connecting. It has to know the names of the permissions by then.
	/// </summary>
	[Theory]
	[InlineData("i_channel_join_power", "i_channel_join_power is too low")]
	[InlineData("b_channel_join_permanent", "b_channel_join_permanent is missing")]
	public async Task RefusedChannelNamesThePermission(string permission, string problem)
	{
		server.Permissions = ["b_serverinstance_help_view", "a_permission_of_a_newer_server", permission];
		server.Refused = new HashSet<string> { "clientmove" };

		Assert.Equal($"The channel cannot be joined: insufficient client permissions ({problem}).", await Connect("Music"));
	}

	[Theory]
	[InlineData]
	[InlineData("a_permission_of_a_newer_server")]
	public async Task RefusedChannelIsReportedWithoutThePermissionWhenItsNameIsNotKnown(params string[] permissions)
	{
		server.Permissions = permissions;
		server.Refused = new HashSet<string> { "clientmove" };

		Assert.Equal("The channel cannot be joined: insufficient client permissions.", await Connect("Music"));
	}

	private async Task<string?> Connect(string channel)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		return await connection.ConnectAsync(
			new ConnectionSettings(server.Address, "Music", channel, Identity, null, null), timeout.Token);
	}

	public async ValueTask DisposeAsync()
	{
		await connection.DisconnectAsync(TestContext.Current.CancellationToken);
		await server.DisposeAsync();
	}
}
