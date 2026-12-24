using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Fossegrim.Core.Bots;
using Microsoft.Extensions.Logging.Abstractions;
using TSLib;
using TSLib.Commands;
using TSLib.Full;
using TSLib.Testing;

namespace Fossegrim.TeamSpeak.Tests;

/// <summary>
/// Packets that the TeamSpeak server did not send, or would never send. Anyone who reaches the port of the bot can send
/// some. None may end the bot or its connection, or be taken for a command.
/// </summary>
public sealed class ForgedPacketTests : IAsyncDisposable
{
	private static readonly Secret Identity = new TeamSpeakIdentities().Create();

	// The signature of all greetings, and that of what is not encrypted before the keys are exchanged. Both are the same for everyone.
	private static readonly byte[] SignatureOfGreetings = "TS3INIT1"u8.ToArray();
	private static readonly byte[] SignatureBeforeTheKeys = new byte[8];

	/// <summary>How a server refuses a greeting.</summary>
	private static readonly byte[] Refusal = [1, 0, 0, 2, 0];

	private const byte Unencrypted = 0x80;

	private readonly IVoiceConnection connection = new TeamSpeakConnectionFactory(NullLoggerFactory.Instance, TimeProvider.System).Create();
	private readonly Channel<string> messages = Channel.CreateUnbounded<string>();
	private readonly Channel<ConnectionEvent> changes = Channel.CreateUnbounded<ConnectionEvent>();
	private readonly UdpClient stranger = new(new IPEndPoint(IPAddress.Loopback, 0));
	private FakeTeamSpeakServer server = FakeTeamSpeakServer.Start();

	public ForgedPacketTests()
	{
		connection.MessageReceived += message => messages.Writer.TryWrite(message.Text);
		connection.ConnectionChanged += change => changes.Writer.TryWrite(change);
	}

	public static TheoryData<int> UnknownTypes => [9, 10, 11, 12, 13, 14, 15];

	[Theory]
	[MemberData(nameof(UnknownTypes))]
	public async Task PacketOfAnUnknownTypeFromAStrangerDoesNotDisturbConnecting(int type)
	{
		server.Greeted = client => Send(client, SignatureBeforeTheKeys, type, [1, 2, 3]);

		await Connect(server.Address);

		await IsStillConnected();
	}

	[Theory]
	[MemberData(nameof(UnknownTypes))]
	public async Task PacketOfAnUnknownTypeFromTheServerIsDropped(int type)
	{
		await Connect(server.Address);

		server.SendUnencrypted((PacketType)type, [1, 2, 3]);

		await IsStillConnected();
	}

	[Theory]
	[InlineData(PacketType.Command)]
	[InlineData(PacketType.CommandLow)]
	public async Task CommandThatNobodyEncryptedIsDropped(PacketType type)
	{
		await Connect(server.Address);

		server.SendUnencrypted(type, Encoding.UTF8.GetBytes(TextMessage("!stop")));

		await IsStillConnected();
	}

	/// <summary>Once the greetings are over, only someone else would refuse one.</summary>
	[Fact]
	public async Task RefusedGreetingAfterTheConnectionIsMadeDoesNotEndIt()
	{
		await Connect(server.Address);

		Send(server.ClientAddress!, SignatureOfGreetings, (int)PacketType.Init1, Refusal);
		server.SendUnencrypted(PacketType.Init1, Refusal);

		await IsStillConnected();
	}

	/// <summary>Otherwise anyone could keep the bot from connecting, by being faster than the server.</summary>
	[Fact]
	public async Task StrangerCannotRefuseTheBotInThePlaceOfTheServer()
	{
		server.Greeted = client => Send(client, SignatureOfGreetings, (int)PacketType.Init1, Refusal);

		await Connect(server.Address);

		await IsStillConnected();
	}

	/// <summary>
	/// Pings and confirmations are never encrypted. Whoever reads along could otherwise confirm commands of the bot that never
	/// arrived.
	/// </summary>
	[Fact]
	public async Task OnlyTheServerIsHeard()
	{
		await Connect(server.Address);

		server.SendUnencrypted(PacketType.Ping, [], number: 100, from: stranger);
		server.SendUnencrypted(PacketType.Ping, [], number: 200);

		using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		patience.CancelAfter(TimeSpan.FromSeconds(10));
		while (server.AnsweredPings.Count == 0)
			await Task.Delay(10, patience.Token);
		Assert.Equal([200], server.AnsweredPings);
	}

	/// <summary>In the released program, a check that fails ends all bots.</summary>
	[Fact]
	public async Task ServerThatWelcomesTheBotTwiceIsNotLeft()
	{
		using var checks = new FailedChecks();
		await Connect(server.Address);

		server.Send(TsCommand.BuildToString("initserver",
			new CommandParameter("virtualserver_name", "Fake"),
			new CommandParameter("virtualserver_platform", "Linux"),
			new CommandParameter("virtualserver_version", "3.13.7 [Build: 1655727713]"),
			new CommandParameter("acn", "Music"),
			new CommandParameter("aclid", FakeTeamSpeakServer.ClientId),
			new CommandParameter("pv", 7)));

		await IsStillConnected();
		Assert.Empty(checks.Messages);
	}

	/// <summary>
	/// The server that was asked at 127.0.1.1, which many systems give their own name, answers from 127.0.0.1. So do others
	/// that have several addresses.
	/// </summary>
	[Fact]
	public async Task ServerMayAnswerFromAnotherOfItsAddresses()
	{
		if (!OperatingSystem.IsLinux())
			Assert.Skip("Only Linux has all of 127.0.0.0/8 without any setup.");
		await server.DisposeAsync();
		server = FakeTeamSpeakServer.StartOnAllAddresses();

		await Connect($"127.0.1.1:{server.Port}");

		await IsStillConnected();
	}

	/// <summary>Whoever repeats the number of the greeting counts as the server. A stranger does not know it.</summary>
	[Fact]
	public async Task StrangerCannotTakeThePlaceOfTheServer()
	{
		server.Greeted = client => Send(client, SignatureOfGreetings, (int)PacketType.Init1, [1, .. new byte[20]]);

		await Connect(server.Address);

		await IsStillConnected();
	}

	[Fact]
	public async Task ServerThatDoesNotRepeatTheGreetingIsKnownByItsAddress()
	{
		server.RepeatsGreeting = false;

		await Connect(server.Address);

		await IsStillConnected();
	}

	public async ValueTask DisposeAsync()
	{
		await connection.DisconnectAsync(TestContext.Current.CancellationToken);
		await server.DisposeAsync();
		stranger.Dispose();
	}

	private async Task Connect(string address)
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		Assert.Null(await connection.ConnectAsync(new ConnectionSettings(address, "Music", null, Identity, null, null), timeout.Token));
	}

	/// <summary>The next thing the bot hears is what the server says now, and nothing happened to the connection.</summary>
	private async Task IsStillConnected()
	{
		server.Send(TextMessage("still here"));

		Assert.Equal("still here",
			await messages.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
		Assert.False(changes.Reader.TryPeek(out _));
	}

	private void Send(IPEndPoint client, byte[] signature, int type, byte[] data)
	{
		byte[] packet = [.. signature, 0, 1, (byte)(Unencrypted | type), .. data];
		stranger.Send(packet, packet.Length, client);
	}

	/// <summary>Collects the checks of the program that failed, before anyone else handles them.</summary>
	private sealed class FailedChecks : TraceListener
	{
		private ImmutableList<string> messages = [];

		public FailedChecks() => Trace.Listeners.Insert(0, this);

		public IReadOnlyList<string> Messages => messages;

		public override void Fail(string? message, string? detailMessage) =>
			ImmutableInterlocked.Update(ref messages, all => all.Add($"{message} {detailMessage}"));

		public override void Write(string? message) { }

		public override void WriteLine(string? message) { }

		protected override void Dispose(bool disposing) => Trace.Listeners.Remove(this);
	}

	private static string TextMessage(string text) => TsCommand.BuildToString("notifytextmessage",
		new CommandParameter("targetmode", 2),
		new CommandParameter("msg", text),
		new CommandParameter("invokerid", 5),
		new CommandParameter("invokername", "Alice"),
		new CommandParameter("invokeruid", "alice="));
}
