using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;

namespace Fossegrim.Server.Installation;

/// <summary>The Linux system this process runs on.</summary>
internal sealed class HostOperatingSystem(TimeProvider time) : IOperatingSystem
{
	/// <summary>A system command that runs longer or prints more is killed.</summary>
	internal static readonly ProcessLimits CommandLimits = new(TimeSpan.FromMinutes(2), 64 * 1024, 64 * 1024);

	private const UnixFileMode Readable = UnixFileMode.UserRead | UnixFileMode.UserWrite
		| UnixFileMode.GroupRead | UnixFileMode.OtherRead;

	private const UnixFileMode Executable = Readable
		| UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

	public bool IsRoot => Environment.IsPrivilegedProcess;

	// A program of one file has no location for its assemblies.
	public string? ProgramFile =>
		string.IsNullOrEmpty(typeof(HostOperatingSystem).Assembly.Location) ? Environment.ProcessPath : null;

	public CommandResult Run(string program, params string[] arguments)
	{
		ProcessResult result;
		try
		{
			result = new ProcessRunner(time).RunAsync(new ProcessRequest(program, arguments), CommandLimits, CancellationToken.None)
				.GetAwaiter().GetResult();
		}
		catch (MediaException e)
		{
			// It could not be started, took too long or printed too much.
			throw new CommandException(e.Message);
		}
		return new CommandResult(result.ExitCode, (result.Output + result.Error).Trim());
	}

	public string? ReadFile(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

	public void WriteFile(string path, string content)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, content);
		File.SetUnixFileMode(path, Readable);
	}

	public void CopyProgram(string from, string to)
	{
		var directory = Path.GetDirectoryName(to)!;
		Directory.CreateDirectory(directory, Executable);
		// A new file under the old name, so that a running program keeps its file.
		var temporary = Path.Combine(directory, $".{Path.GetFileName(to)}.new");
		File.Copy(from, temporary, overwrite: true);
		File.SetUnixFileMode(temporary, Executable);
		File.Move(temporary, to, overwrite: true);
	}

	public void Link(string path, string target)
	{
		// Something else of that name stays as it is.
		if (new FileInfo(path) is { Exists: true, LinkTarget: null })
			return;
		File.Delete(path);
		File.CreateSymbolicLink(path, target);
	}
}
