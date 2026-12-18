using System.Text;

namespace Fossegrim.Server.Tests;

/// <summary>Base of tests on the main seam. Starts servers that share one fresh data directory and clock.</summary>
public abstract class ServerTest : IDisposable
{
	private readonly TemporaryDirectory directory = new();
	private readonly List<InMemoryServer> servers = [];

	protected ServerTest() => DataDirectory = directory.NewPath("data");

	protected string DataDirectory { get; }

	private protected TestClock Clock { get; } = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

	/// <param name="prepare">Sets up the fakes of the server before it starts.</param>
	private protected InMemoryServer StartServer(bool realVoice = false, Action<InMemoryServer>? prepare = null, bool realMedia = false)
	{
		var server = new InMemoryServer(DataDirectory, Clock) { RealVoice = realVoice, RealMedia = realMedia };
		servers.Add(server);
		prepare?.Invoke(server);
		server.StartServer();
		return server;
	}

	/// <summary>
	/// A file of the data directory while the server may still write it.
	/// </summary>
	protected static async Task<string> ReadWhileTheServerRuns(string file, Encoding encoding)
	{
		await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using var reader = new StreamReader(stream, encoding);
		return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
	}

	public void Dispose()
	{
		servers.ForEach(server => server.Dispose());
		directory.Dispose();
		GC.SuppressFinalize(this);
	}
}
