using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using TSLib.Commands;
using TSLib.Full;

namespace TSLib.Testing;

/// <summary>
/// A TeamSpeak server on a loopback port that is just good enough for one client: it does the handshake with the old
/// key exchange, answers every command with success, moves the client where it asks to, counts the voice packets it gets
/// and can hand out one file.
/// Lost packets are not sent again.
/// </summary>
public sealed class FakeTeamSpeakServer : IAsyncDisposable
{
	/// <summary>The client ID the server gives the client.</summary>
	public const ushort ClientId = 2;

	private const int MaxContent = 480;

	private static readonly IdentityData Identity = IdentityData.GenerateNewIdentity(0);

	private readonly UdpClient udp;
	private readonly TcpListener fileTransfer = new(IPAddress.Loopback, 0);
	private readonly TsCrypt crypt = new(Identity);
	private readonly CancellationTokenSource stopping = new();
	private readonly Lock gate = new();
	private readonly HashSet<(PacketType, ushort)> received = [];
	private readonly ushort[] packetIds = new ushort[TsCrypt.PacketTypeKinds];
	private readonly Task receiving;
	private readonly Task transferring;

	private ImmutableList<string> commands = [];
	private ImmutableList<ushort> answeredPings = [];
	private int voicePackets;
	private IPEndPoint? client;
	private bool keysExchanged;
	private List<byte>? fragments;
	private bool fragmentsCompressed;
	private string nickname = "";

	private FakeTeamSpeakServer(IPAddress address)
	{
		udp = new UdpClient(new IPEndPoint(address, 0));
		fileTransfer.Start();
		receiving = ReceiveAsync();
		transferring = TransferAsync();
	}

	public static FakeTeamSpeakServer Start() => new(IPAddress.Loopback);

	/// <summary>
	/// Listens on all addresses of the machine, as a real server does. Then the machine chooses which one an answer comes
	/// from: asked at 127.0.1.1, it answers from 127.0.0.1.
	/// </summary>
	public static FakeTeamSpeakServer StartOnAllAddresses() => new(IPAddress.Any);

	/// <summary>Where the client connects to.</summary>
	public string Address => udp.Client.LocalEndPoint!.ToString()!;

	public int Port => ((IPEndPoint)udp.Client.LocalEndPoint!).Port;

	/// <summary>
	/// Whether the server repeats the random number of the greeting, as most do. Some networks were seen to get another one.
	/// </summary>
	public bool RepeatsGreeting { get; set; } = true;

	/// <summary>Called with the address of the client when it greets the server, before the server answers.</summary>
	public Action<IPEndPoint>? Greeted { get; set; }

	/// <summary>Where the client sends from, once it has sent something.</summary>
	public IPEndPoint? ClientAddress => client;

	/// <summary>The key the server hands out for a download.</summary>
	public string TransferKey { get; set; } = "transfer-key";

	/// <summary>What a download gets.</summary>
	public byte[] File { get; set; } = "file"u8.ToArray();

	/// <summary>The channels the client sees. Set before the client connects.</summary>
	public IReadOnlyList<FakeChannel> Channels { get; set; } = [new(1, 0, "Default Channel", IsDefault: true)];

	/// <summary>The channel the client is in once it is connected, whichever one it asked for.</summary>
	public ulong EntryChannel { get; set; } = 1;

	/// <summary>
	/// The commands the server refuses for missing permissions, by name, as a server does to a guest. Set before the
	/// client sends them.
	/// </summary>
	public IReadOnlySet<string> Refused { get; set; } = new HashSet<string>();

	/// <summary>
	/// The names of the permissions, in the order of their numbers from 1 on. What the server refuses is for want of the
	/// last one. Empty for a server that does not tell them.
	/// </summary>
	public IReadOnlyList<string> Permissions { get; set; } = [];

	/// <summary>Every command the client sent, as text, including the one in the handshake.</summary>
	public IReadOnlyList<string> Commands => commands;

	/// <summary>The numbers of the pings that the client answered.</summary>
	public IReadOnlyList<ushort> AnsweredPings => answeredPings;

	/// <summary>How many voice packets the client sent.</summary>
	public int VoicePackets => Volatile.Read(ref voicePackets);

	/// <summary>Waits for a command the client sent and returns it.</summary>
	public async Task<string> Received(string name, CancellationToken cancellationToken)
	{
		using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		patience.CancelAfter(TimeSpan.FromSeconds(10));
		while (true)
		{
			if (commands.Find(command => NameOf(command) == name) is { } found)
				return found;
			await Task.Delay(10, patience.Token);
		}
	}

	/// <summary>Sends a command or notification to the client.</summary>
	public void Send(string command)
	{
		lock (gate)
			SendCommand(command);
	}

	/// <summary>
	/// Sends a packet that nobody encrypted, as someone can who reads along: the signature it needs stands in every ping.
	/// </summary>
	/// <param name="number">That of the next packet of the server unless given.</param>
	/// <param name="from">Whose address it comes from; the server's unless given.</param>
	public void SendUnencrypted(PacketType type, byte[] data, ushort? number = null, UdpClient? from = null)
	{
		lock (gate)
		{
			var packet = new Packet<S2C>(data, type, number ?? (type <= PacketType.Init1 ? packetIds[(int)type] : (ushort)0), 0);
			packet.PacketFlags |= PacketFlags.Unencrypted;
			crypt.Encrypt(ref packet);
			(from ?? udp).Send(packet.Raw, packet.Raw.Length, client);
		}
	}

	public async ValueTask DisposeAsync()
	{
		await stopping.CancelAsync();
		udp.Dispose();
		fileTransfer.Stop();
		await Task.WhenAll(receiving, transferring).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		stopping.Dispose();
	}

	private async Task ReceiveAsync()
	{
		while (!stopping.IsCancellationRequested)
		{
			var datagram = await udp.ReceiveAsync(stopping.Token);
			lock (gate)
			{
				client = datagram.RemoteEndPoint;
				Handle(datagram.Buffer);
			}
		}
	}

	private void Handle(byte[] datagram)
	{
		if (Packet<C2S>.FromRaw(datagram) is not { } packet || !crypt.Decrypt(ref packet))
			return;

		switch (packet.PacketType)
		{
		case PacketType.Init1:
			HandleInit(packet.Data);
			break;

		case PacketType.Command:
		case PacketType.CommandLow:
			Send(PacketType.Command == packet.PacketType ? PacketType.Ack : PacketType.AckLow, IdOf(packet.PacketId));
			if (received.Add((packet.PacketType, packet.PacketId)))
				Collect(packet);
			break;

		case PacketType.Voice:
			Interlocked.Increment(ref voicePackets);
			break;

		case PacketType.Ping:
			Send(PacketType.Pong, IdOf(packet.PacketId), PacketFlags.Unencrypted);
			break;

		case PacketType.Pong:
			answeredPings = answeredPings.Add(BinaryPrimitives.ReadUInt16BigEndian(packet.Data));
			break;
		}
	}

	private void HandleInit(byte[] data)
	{
		switch (data[4])
		{
		case 0:
			Greeted?.Invoke(client!);
			var cookie = new byte[21];
			cookie[0] = 1;
			Random.Shared.NextBytes(cookie.AsSpan(1));
			if (RepeatsGreeting)
			{
				data.AsSpan(9, 4).CopyTo(cookie.AsSpan(17));
				cookie.AsSpan(17).Reverse();
			}
			Send(PacketType.Init1, cookie, PacketFlags.Unencrypted);
			break;

		case 2:
			// A puzzle that is solved at once: x = 1, n = 3, level 1.
			var puzzle = new byte[1 + 64 + 64 + 4 + 100];
			puzzle[0] = 3;
			puzzle[64] = 1;
			puzzle[128] = 3;
			BinaryPrimitives.WriteInt32BigEndian(puzzle.AsSpan(129), 1);
			Send(PacketType.Init1, puzzle, PacketFlags.Unencrypted);
			break;

		case 4 when !keysExchanged:
			var initiv = Encoding.UTF8.GetString(data.AsSpan(4 + 1 + 232 + 64));
			commands = commands.Add(initiv);
			var parameters = Parameters(initiv);
			var beta = Convert.ToBase64String(RandomNumberGenerator.GetBytes(10));
			SendCommand(TsCommand.BuildToString("initivexpand",
				new CommandParameter("alpha", parameters["alpha"]),
				new CommandParameter("beta", beta),
				new CommandParameter("omega", Identity.PublicKeyString)));
			crypt.CryptoInit(parameters["alpha"], beta, parameters["omega"]).Unwrap();
			keysExchanged = true;
			break;
		}
	}

	private void Collect(Packet<C2S> packet)
	{
		if (fragments is not null)
		{
			fragments.AddRange(packet.Data);
			if (!packet.FragmentedFlag)
				return;
			var whole = fragments.ToArray();
			fragments = null;
			Answer(Decompress(whole, fragmentsCompressed));
		}
		else if (packet.FragmentedFlag)
		{
			fragments = [.. packet.Data];
			fragmentsCompressed = packet.CompressedFlag;
		}
		else
		{
			Answer(Decompress(packet.Data, packet.CompressedFlag));
		}
	}

	private static string Decompress(byte[] data, bool compressed) =>
		Encoding.UTF8.GetString(compressed ? QuickerLz.Decompress(data, PacketHandlerConst.MaxDecompressedSize) : data);

	private void Answer(string command)
	{
		commands = commands.Add(command);
		var parameters = Parameters(command);
		switch (NameOf(command))
		{
		case "clientinit":
			nickname = parameters["client_nickname"];
			// A real server sends some of these back as well.
			SendCommand(TsCommand.BuildToString("initserver",
				new CommandParameter("virtualserver_name", "Fake"),
				new CommandParameter("virtualserver_platform", "Linux"),
				new CommandParameter("virtualserver_version", "3.13.7 [Build: 1655727713]"),
				new CommandParameter("acn", nickname),
				new CommandParameter("aclid", ClientId),
				new CommandParameter("pv", 7),
				new CommandParameter("client_server_password", parameters["client_server_password"]),
				new CommandParameter("client_default_channel_password", parameters["client_default_channel_password"]),
				new CommandParameter("client_default_token", parameters["client_default_token"])));
			foreach (var channel in Channels)
				SendCommand(TsCommand.BuildToString("channellist",
					new CommandParameter("cid", channel.Id),
					new CommandParameter("cpid", channel.Parent),
					new CommandParameter("channel_name", channel.Name),
					new CommandParameter("channel_order", 0),
					new CommandParameter("channel_flag_default", channel.IsDefault)));
			SendCommand(TsCommand.BuildToString("channellistfinished"));
			SendCommand(TsCommand.BuildToString("notifycliententerview",
				new CommandParameter("reasonid", 0),
				new CommandParameter("ctid", EntryChannel),
				new CommandParameter("clid", ClientId),
				new CommandParameter("client_nickname", nickname),
				new CommandParameter("client_unique_identifier", parameters["hwid"])));
			break;

		case "clientmove" when !Refused.Contains("clientmove"):
			SendCommand(TsCommand.BuildToString("notifyclientmoved",
				new CommandParameter("clid", parameters["clid"]),
				new CommandParameter("reasonid", 0),
				new CommandParameter("ctid", parameters["cid"])));
			break;

		case "permissionlist":
			SendCommand(string.Join('|', Permissions.Select(name => $"permname={name} permdesc=")
				.Prepend($"notifypermissionlist group_id_end={Permissions.Count}")));
			break;

		case "clientdisconnect":
			SendCommand(TsCommand.BuildToString("notifyclientleftview",
				new CommandParameter("reasonid", 8),
				new CommandParameter("reasonmsg", parameters["reasonmsg"]),
				new CommandParameter("ctid", 0),
				new CommandParameter("cfid", 1),
				new CommandParameter("clid", ClientId)));
			break;

		case "ftinitdownload":
			SendCommand(TsCommand.BuildToString("notifystartdownload",
				new CommandParameter("clientftfid", parameters["clientftfid"]),
				new CommandParameter("serverftfid", 7),
				new CommandParameter("ftkey", TransferKey),
				new CommandParameter("port", ((IPEndPoint)fileTransfer.LocalEndpoint).Port),
				new CommandParameter("size", File.Length),
				new CommandParameter("proto", 1)));
			break;
		}

		if (parameters.TryGetValue("return_code", out var returnCode))
			SendCommand(Refused.Contains(NameOf(command))
				? $"error id=2568 msg=insufficient\\sclient\\spermissions failed_permid={Math.Max(Permissions.Count, 1)} return_code={returnCode}"
				: $"error id=0 msg=ok return_code={returnCode}");
	}

	private async Task TransferAsync()
	{
		while (!stopping.IsCancellationRequested)
		{
			using var connection = await fileTransfer.AcceptTcpClientAsync(stopping.Token);
			await using var stream = connection.GetStream();
			var key = new byte[Encoding.ASCII.GetByteCount(TransferKey)];
			await stream.ReadExactlyAsync(key, stopping.Token);
			if (Encoding.ASCII.GetString(key) == TransferKey)
				await stream.WriteAsync(File, stopping.Token);
		}
	}

	private void SendCommand(string command)
	{
		var data = Encoding.UTF8.GetBytes(command);
		if (data.Length > MaxContent)
			throw new InvalidOperationException("The fake server cannot split commands.");
		Send(PacketType.Command, data, PacketFlags.Newprotocol);
	}

	private void Send(PacketType type, byte[] data, PacketFlags flags = PacketFlags.None)
	{
		if (client is null)
			return;
		var id = type == PacketType.Init1 ? (ushort)101 : packetIds[(int)type]++;
		var packet = new Packet<S2C>(data, type, id, 0);
		packet.PacketFlags |= flags;
		crypt.Encrypt(ref packet);
		udp.Send(packet.Raw, packet.Raw.Length, client);
	}

	private static byte[] IdOf(ushort packetId)
	{
		var data = new byte[2];
		BinaryPrimitives.WriteUInt16BigEndian(data, packetId);
		return data;
	}

	private static string NameOf(string command) => command.Split(' ', 2)[0];

	private static Dictionary<string, string> Parameters(string command) => command
		.Split(' ', StringSplitOptions.RemoveEmptyEntries)
		.Skip(1)
		.Select(part => part.Split('=', 2))
		.ToDictionary(pair => pair[0], pair => pair.Length > 1 ? TsString.Unescape(pair[1]) : "");
}

/// <param name="Parent">0 for a channel on the top level.</param>
public sealed record FakeChannel(ulong Id, ulong Parent, string Name, bool IsDefault = false);
