using Fossegrim.Server.Configuration;

namespace Fossegrim.Server.Storage;

/// <summary>The directory with everything the server keeps.</summary>
internal sealed class DataDirectory(ServerOptions options)
{
	private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
	private const UnixFileMode OwnerOnlyDirectory = OwnerOnlyFile | UnixFileMode.UserExecute;

	public string Path { get; } = options.DataDirectory;

	public string DatabaseFile { get; } = System.IO.Path.Combine(options.DataDirectory, "fossegrim.db");

	public string SecretsDirectory { get; } = System.IO.Path.Combine(options.DataDirectory, "secrets");

	public string LogsDirectory { get; } = System.IO.Path.Combine(options.DataDirectory, "logs");

	/// <summary>The server's own copy of yt-dlp.</summary>
	public string ToolsDirectory { get; } = System.IO.Path.Combine(options.DataDirectory, "tools");

	/// <summary>
	/// Creates what is missing, so that only the user of the server can open it. An existing data directory keeps its
	/// permissions, because others may share it on purpose; what is in it is made private on every start.
	/// </summary>
	public void Create()
	{
		if (!Directory.Exists(Path))
			Directory.CreateDirectory(Path, OwnerOnlyDirectory);
		foreach (var directory in (string[])[SecretsDirectory, LogsDirectory, ToolsDirectory])
		{
			Directory.CreateDirectory(directory, OwnerOnlyDirectory);
			File.SetUnixFileMode(directory, OwnerOnlyDirectory);
		}
		using (new FileStream(DatabaseFile, new FileStreamOptions
		{
			Mode = FileMode.OpenOrCreate,
			Access = FileAccess.ReadWrite,
			UnixCreateMode = OwnerOnlyFile,
		})) { }
		File.SetUnixFileMode(DatabaseFile, OwnerOnlyFile);
	}
}
