using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace Fossegrim.Media.Tests;

/// <summary>
/// Answers in place of GitHub with the recorded release of yt-dlp. Downloads nothing: the program is a few bytes that the
/// test gives, and the checksum file lists what the test says.
/// </summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
	public const string RecordedVersion = "2026.11.23";
	public const string LatestRelease = "https://github.com/yt-dlp/yt-dlp/releases/latest";

	/// <summary>The program for Linux on x64, and the archive it is in.</summary>
	public const string Program = "yt-dlp_linux";
	public const string Archive = "yt-dlp_linux.zip";

	private ImmutableDictionary<string, Func<HttpResponseMessage>> answers = ImmutableDictionary<string, Func<HttpResponseMessage>>.Empty;
	private ImmutableList<HttpRequestMessage> requests = [];
	private Task open = Task.CompletedTask;

	/// <summary>The recorded checksum file of the release 2026.11.23.</summary>
	public static string RecordedChecksums => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recorded", "yt-dlp-release", "SHA2-256SUMS"));

	/// <summary>Every request, in order.</summary>
	public IReadOnlyList<HttpRequestMessage> Requests => requests;

	public IEnumerable<string> RequestedAddresses => requests.Select(request => request.RequestUri!.AbsoluteUri);

	/// <summary>
	/// Makes <paramref name="version"/> the latest release, as recorded for 2026.11.23. Its archive for Linux on x64 has the
	/// given program, and the checksum file lists the checksum of that archive, unless <paramref name="checksums"/> is given.
	/// </summary>
	public void Release(string version, byte[] program, string? checksums = null)
	{
		var archive = ArchiveWith(program);
		Redirect(LatestRelease, $"https://github.com/yt-dlp/yt-dlp/releases/tag/{version}");
		var download = $"https://github.com/yt-dlp/yt-dlp/releases/download/{version}/";
		Answer(download + "SHA2-256SUMS", () => Text(checksums ?? ChecksumsWith(Archive, archive)));
		Answer(download + Archive, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) });
	}

	/// <summary>An archive like that of a release: the program, and what it needs in a folder beside it.</summary>
	private static byte[] ArchiveWith(byte[] program)
	{
		var archive = new MemoryStream();
		using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
		{
			Add("_internal/base_library.zip", [1, 2, 3], "644");
			Add(Program, program, "755");

			void Add(string name, byte[] content, string mode)
			{
				var entry = zip.CreateEntry(name);
				entry.ExternalAttributes = Convert.ToInt32("100" + mode, 8) << 16;
				using var file = entry.Open();
				file.Write(content);
			}
		}
		return archive.ToArray();
	}

	/// <summary>The recorded checksum file, with the line of <paramref name="asset"/> changed to the checksum of <paramref name="content"/>.</summary>
	public static string ChecksumsWith(string asset, byte[] content) =>
		string.Join('\n', RecordedChecksums.Split('\n').Select(line =>
			line.EndsWith("  " + asset, StringComparison.Ordinal)
				? $"{Convert.ToHexStringLower(SHA256.HashData(content))}  {asset}"
				: line));

	public void Answer(string address, Func<HttpResponseMessage> answer) =>
		ImmutableInterlocked.Update(ref answers, all => all.SetItem(address, answer));

	/// <summary>Answers with the page at <paramref name="target"/>, as after following a redirect to it.</summary>
	public void Redirect(string address, string target) => Answer(address, () => new HttpResponseMessage(HttpStatusCode.OK)
	{
		RequestMessage = new HttpRequestMessage(HttpMethod.Head, target),
	});

	/// <summary>From now on GitHub cannot be reached.</summary>
	public void GoOffline() =>
		ImmutableInterlocked.Update(ref answers, _ => ImmutableDictionary<string, Func<HttpResponseMessage>>.Empty);

	/// <summary>From now on requests are answered only once the returned gate is opened.</summary>
	public TaskCompletionSource Hold()
	{
		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		open = gate.Task;
		return gate;
	}

	public static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
	{
		ImmutableInterlocked.Update(ref requests, all => all.Add(request));
		await open.WaitAsync(cancellationToken);
		if (answers.Count == 0)
			throw new HttpRequestException("Name or service not known (github.com:443)");
		return answers.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer)
			? answer()
			: new HttpResponseMessage(HttpStatusCode.NotFound);
	}
}
