using System.Text;

namespace Fossegrim.Server;

/// <summary>What the person at the console types.</summary>
/// <param name="reader">Where the text comes from; <c>null</c> for the keyboard, where nothing that is typed is shown.</param>
internal sealed class ConsoleInput(TextReader? reader)
{
	/// <summary>The keyboard, or whatever is piped into the program.</summary>
	public static ConsoleInput Standard => new(Console.IsInputRedirected ? Console.In : null);

	public bool IsKeyboard => reader is null;

	public string ReadSecret()
	{
		if (reader is not null)
			return reader.ReadLine() ?? "";
		var text = new StringBuilder();
		while (true)
		{
			var key = Console.ReadKey(intercept: true);
			if (key.Key == ConsoleKey.Enter)
			{
				Console.WriteLine();
				return text.ToString();
			}
			if (key.Key == ConsoleKey.Backspace)
				text.Length = Math.Max(0, text.Length - 1);
			else if (!char.IsControl(key.KeyChar))
				text.Append(key.KeyChar);
		}
	}
}
