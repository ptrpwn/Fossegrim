namespace Fossegrim.Server;

/// <summary>What the server shows directly to the person who starts it. Not a log: passwords must not end up in log files.</summary>
internal sealed class ConsoleOutput(TextWriter writer)
{
	public void WriteLine(string line) => writer.WriteLine(line);
}
