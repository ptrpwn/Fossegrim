using Fossegrim.Server.Installation;

namespace Fossegrim.Server.Tests;

/// <summary>
/// An operating system that only records what the program asks of it. Commands succeed unless
/// <see cref="Answer"/> says otherwise; <see cref="OnCommand"/> lets a test act as the system would.
/// </summary>
internal sealed class FakeOperatingSystem : IOperatingSystem
{
	private readonly Lock gate = new();
	private readonly List<string> commands = [];

	public bool IsRoot { get; set; }

	public string? ProgramFile { get; set; } = "/home/admin/Downloads/fossegrim-server";

	/// <summary>The answer to a command, by its command line. Missing commands exit with 0 and print nothing.</summary>
	public Func<string, CommandResult?> Answer { get; set; } = _ => null;

	/// <summary>Called with the command line of every command after it was recorded.</summary>
	public Action<string> OnCommand { get; set; } = _ => { };

	/// <summary>Every command line in the order the program ran them. Arguments with spaces are in single quotes.</summary>
	public IReadOnlyList<string> Commands
	{
		get
		{
			lock (gate)
				return [.. commands];
		}
	}

	/// <summary>The files the program wrote or finds, by path.</summary>
	public Dictionary<string, string> Files { get; } = [];

	/// <summary>The program files that were copied, as source and target.</summary>
	public List<(string From, string To)> Copies { get; } = [];

	public CommandResult Run(string program, params string[] arguments)
	{
		var line = string.Join(' ', [program, .. arguments.Select(argument => argument.Contains(' ') ? $"'{argument}'" : argument)]);
		lock (gate)
			commands.Add(line);
		OnCommand(line);
		return Answer(line) ?? new CommandResult(0, "");
	}

	public string? ReadFile(string path)
	{
		lock (gate)
			return Files.GetValueOrDefault(path);
	}

	public void WriteFile(string path, string content)
	{
		lock (gate)
			Files[path] = content;
	}

	public void CopyProgram(string from, string to)
	{
		lock (gate)
			Copies.Add((from, to));
	}

	/// <summary>The links that were made, with what they lead to.</summary>
	public Dictionary<string, string> Links { get; } = [];

	public void Link(string path, string target) => Links[path] = target;
}
