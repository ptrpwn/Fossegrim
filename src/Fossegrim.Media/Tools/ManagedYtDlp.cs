using System.Runtime.InteropServices;

namespace Fossegrim.Media.Tools;

/// <summary>
/// The server's own yt-dlp. Each version has a folder of its own, where it lies unpacked: so it starts in half the time of
/// the single file, which unpacks 85 MB into the temporary files every time and leaves them there when it is killed.
/// </summary>
/// <param name="Folder">Where the versions are kept, in the data directory.</param>
/// <param name="Official">What the releases have for this machine; <c>null</c> when there is nothing.</param>
public sealed record ManagedYtDlp(string Folder, YtDlpArchive? Official)
{
	private const string Prefix = "yt-dlp-";

	/// <summary>The program of the latest version that is here; <c>null</c> when there is none.</summary>
	public string? Latest
	{
		get
		{
			if (Official is null || !Directory.Exists(Folder))
				return null;
			// Versions are dates, so they sort like text.
			return Directory.GetDirectories(Folder, Prefix + "*").Order(StringComparer.Ordinal)
				.Select(version => Path.Combine(version, Official.Program))
				.Prepend(SingleFile)
				.LastOrDefault(File.Exists);
		}
	}

	/// <summary>What servers before 1.4.1 kept. It is used until the same or a later version is here unpacked.</summary>
	internal string SingleFile =>
		Path.Combine(Folder, Official?.Program.EndsWith(".exe", StringComparison.Ordinal) == true ? "yt-dlp.exe" : "yt-dlp");

	/// <summary>Where a version is unpacked, before it gets its own folder. An interrupted one is never taken for a version.</summary>
	internal string Unpacking => Path.Combine(Folder, "yt-dlp.unpacking");

	public string FolderOf(string version) => Path.Combine(Folder, Prefix + version);

	/// <summary>The program of a version, whether that is here or not.</summary>
	public string ProgramOf(string version) => Path.Combine(FolderOf(version), Official!.Program);

	/// <summary>Removes the versions before this one, and whatever a download that was interrupted has left.</summary>
	/// <param name="program">The program of the version that stays.</param>
	public void RemoveAllBut(string program)
	{
		var stays = Path.GetRelativePath(Folder, program).Split(Path.DirectorySeparatorChar)[0];
		foreach (var entry in new DirectoryInfo(Folder).GetFileSystemInfos("yt-dlp*").Where(entry => entry.Name != stays))
			try
			{
				if (entry is DirectoryInfo version)
					version.Delete(recursive: true);
				else
					entry.Delete();
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				// Windows keeps what still runs. The next check tries again.
			}
	}

	public static ManagedYtDlp OnThisMachine(string folder) => new(folder, OfficialFor(
		OperatingSystem.IsLinux() ? OSPlatform.Linux : OperatingSystem.IsWindows() ? OSPlatform.Windows
			: OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Create("OTHER"),
		RuntimeInformation.OSArchitecture,
		RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal)));

	/// <summary>The official programs that need no Python, unpacked. See the release files in yt-dlp's README.</summary>
	public static YtDlpArchive? OfficialFor(OSPlatform system, Architecture architecture, bool musl)
	{
		if (system == OSPlatform.Linux)
			return architecture switch
			{
				Architecture.X64 => Named(musl ? "yt-dlp_musllinux" : "yt-dlp_linux"),
				Architecture.Arm64 => Named(musl ? "yt-dlp_musllinux_aarch64" : "yt-dlp_linux_aarch64"),
				_ => null,
			};
		if (system == OSPlatform.Windows)
			return architecture switch
			{
				Architecture.X64 => new YtDlpArchive("yt-dlp_win.zip", "yt-dlp.exe"),
				Architecture.Arm64 => new YtDlpArchive("yt-dlp_win_arm64.zip", "yt-dlp_arm64.exe"),
				_ => null,
			};
		// One program for both.
		if (system == OSPlatform.OSX)
			return architecture is Architecture.X64 or Architecture.Arm64 ? Named("yt-dlp_macos") : null;
		return null;

		static YtDlpArchive Named(string program) => new(program + ".zip", program);
	}
}

/// <summary>yt-dlp for one kind of machine, as its releases have it.</summary>
/// <param name="Asset">The name of the archive.</param>
/// <param name="Program">The name of the program in it.</param>
public sealed record YtDlpArchive(string Asset, string Program);
