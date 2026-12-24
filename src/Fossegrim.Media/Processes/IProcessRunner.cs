namespace Fossegrim.Media.Processes;

/// <summary>
/// Starts external programs directly, never through a shell: each argument reaches the program as it is.
/// Every process has limits and is killed when it exceeds them or is given up.
/// </summary>
public interface IProcessRunner
{
	/// <summary>Runs a program to its end. What it leaves in its temporary files is deleted, also when it is killed.</summary>
	/// <exception cref="Core.Media.MediaException">
	/// The program could not be started, took longer than the timeout or wrote more than the limit; then it is killed.
	/// </exception>
	Task<ProcessResult> RunAsync(ProcessRequest request, ProcessLimits limits, CancellationToken cancellationToken);

	/// <summary>Starts a program whose output is read while it runs.</summary>
	/// <param name="maxErrorBytes">How much of what it writes to its error output is kept.</param>
	/// <exception cref="Core.Media.MediaException">The program could not be started.</exception>
	IRunningProcess Start(ProcessRequest request, int maxErrorBytes);
}

/// <param name="FileName">The program, by path or by name on the search path.</param>
public sealed record ProcessRequest(string FileName, IReadOnlyList<string> Arguments)
{
	public override string ToString() => $"{FileName} {string.Join(' ', Arguments)}";
}

/// <param name="MaxOutputBytes">A program that writes more to its output is killed.</param>
/// <param name="MaxErrorBytes">How much of what it writes to its error output is kept; the rest is dropped.</param>
public sealed record ProcessLimits(TimeSpan Timeout, int MaxOutputBytes, int MaxErrorBytes);

/// <param name="Output">What the program wrote to its output, as UTF-8.</param>
/// <param name="Error">The start of what the program wrote to its error output, as UTF-8.</param>
public sealed record ProcessResult(int ExitCode, string Output, string Error);

/// <summary>A program that runs. Disposing it kills it, if it still runs.</summary>
public interface IRunningProcess : IDisposable
{
	/// <summary>What the program writes to its output.</summary>
	Stream Output { get; }

	/// <summary>Completes with the exit code when the program has ended and <see cref="Error"/> is complete.</summary>
	Task<int> Exited { get; }

	/// <summary>The start of what the program wrote to its error output; complete once it has ended.</summary>
	string Error { get; }
}
