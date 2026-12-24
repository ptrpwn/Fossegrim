namespace Fossegrim.Server.Installation;

/// <summary>What a command printed and how it ended.</summary>
internal sealed record CommandResult(int ExitCode, string Output)
{
	public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Everything the server asks of the operating system to check its own rights and to install itself as a service:
/// running system commands, writing system files and installing the program.
/// </summary>
internal interface IOperatingSystem
{
	/// <summary>Whether this process runs as root.</summary>
	bool IsRoot { get; }

	/// <summary>The executable of this program, or <c>null</c> when it does not consist of one file.</summary>
	string? ProgramFile { get; }

	/// <summary>
	/// Runs a command and waits for its end. Its output contains standard output and standard error. A command that runs
	/// too long or prints too much is killed.
	/// </summary>
	/// <exception cref="CommandException">The command does not exist, ran too long or printed too much.</exception>
	CommandResult Run(string program, params string[] arguments);

	/// <returns><c>null</c> when there is no such file.</returns>
	string? ReadFile(string path);

	/// <summary>Writes a file that everybody may read and only root may change.</summary>
	void WriteFile(string path, string content);

	/// <summary>Replaces the installed program with this one, even while the old one runs.</summary>
	void CopyProgram(string from, string to);

	/// <summary>Makes a command of the program, so that it can be called by its name.</summary>
	void Link(string path, string target);
}

internal static class OperatingSystemCommands
{
	/// <summary>Runs a command that has to succeed.</summary>
	public static void Require(this IOperatingSystem system, string program, params string[] arguments)
	{
		var result = system.Run(program, arguments);
		if (!result.Succeeded)
			throw new CommandException(
				$"{program} {string.Join(' ', arguments)} failed with exit code {result.ExitCode}: {result.Output}".TrimEnd(' ', ':'));
	}
}
