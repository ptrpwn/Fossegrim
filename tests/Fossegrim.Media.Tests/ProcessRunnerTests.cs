using System.Text;
using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;
using Microsoft.Extensions.Time.Testing;

namespace Fossegrim.Media.Tests;

/// <summary>The real process runner, with small programs that every Unix system has. Never yt-dlp or ffmpeg.</summary>
public sealed class ProcessRunnerTests
{
	private static readonly ProcessLimits Generous = new(TimeSpan.FromSeconds(30), 1024 * 1024, 1024);

	private readonly FakeTimeProvider clock = new();
	private readonly ProcessRunner runner;

	public ProcessRunnerTests()
	{
		Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "Needs the programs of a Unix system.");
		runner = new ProcessRunner(clock);
	}

	[Fact]
	public async Task EveryArgumentReachesTheProgramAsItIsWithoutAShell()
	{
		var result = await runner.RunAsync(
			new ProcessRequest("printf", ["%s|", "two words", "$(touch /tmp/fossegrim-injected)", "a;b", "--", "-x"]),
			Generous, TestContext.Current.CancellationToken);

		Assert.Equal(0, result.ExitCode);
		Assert.Equal("two words|$(touch /tmp/fossegrim-injected)|a;b|--|-x|", result.Output);
		Assert.False(File.Exists("/tmp/fossegrim-injected"));
	}

	[Fact]
	public async Task ExitCodeAndErrorOutputAreKept()
	{
		var result = await runner.RunAsync(new ProcessRequest("sh", ["-c", "echo oops >&2; exit 3"]), Generous,
			TestContext.Current.CancellationToken);

		Assert.Equal(3, result.ExitCode);
		Assert.Equal("oops\n", result.Error);
	}

	[Fact]
	public async Task ProgramGetsNothingToRead()
	{
		var result = await runner.RunAsync(new ProcessRequest("cat", []), Generous, TestContext.Current.CancellationToken);

		Assert.Equal("", result.Output);
	}

	[Fact]
	public async Task ProgramThatTakesTooLongIsKilled()
	{
		var running = runner.RunAsync(new ProcessRequest("sleep", ["60"]), Generous with { Timeout = TimeSpan.FromSeconds(30) },
			TestContext.Current.CancellationToken);

		clock.Advance(TimeSpan.FromSeconds(30));

		var error = await Assert.ThrowsAsync<MediaException>(() => running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal("sleep did not answer within 30 seconds.", error.Message);
	}

	[Fact]
	public async Task ProgramThatWritesTooMuchIsKilled()
	{
		var error = await Assert.ThrowsAsync<MediaException>(() =>
			runner.RunAsync(new ProcessRequest("yes", []), Generous with { MaxOutputBytes = 100_000 }, TestContext.Current.CancellationToken)
				.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

		Assert.Equal("yes wrote more than 100000 bytes.", error.Message);
	}

	[Fact]
	public async Task ErrorOutputBeyondItsLimitIsDropped()
	{
		var result = await runner.RunAsync(new ProcessRequest("sh", ["-c", "yes | head -c 100000 >&2; echo done"]),
			Generous with { MaxErrorBytes = 10 }, TestContext.Current.CancellationToken);

		Assert.Equal("y\ny\ny\ny\ny\n", result.Error);
		Assert.Equal("done\n", result.Output);
	}

	/// <summary>A yt-dlp that is one file unpacks 85 MB at every start. Killed ones filled the disk with that.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TemporaryFilesAreDeletedEvenWhenTheProgramIsKilled(bool killed)
	{
		var told = Path.GetTempFileName();
		try
		{
			// The file is there once both are written.
			var running = runner.RunAsync(new ProcessRequest("sh", ["-c",
				"mkdir \"$TMPDIR/unpacked\"; echo much > \"$TMPDIR/unpacked/library\"; ls \"$TMPDIR/unpacked\" > \"$1\"; printf %s \"$TMPDIR\" >> \"$1\"; exec sleep \"$2\"",
				"sh", told, killed ? "60" : "0"]), Generous, TestContext.Current.CancellationToken);
			if (killed)
			{
				while (!(await File.ReadAllTextAsync(told, TestContext.Current.CancellationToken)).Contains('/', StringComparison.Ordinal))
					await Task.Delay(10, TestContext.Current.CancellationToken);
				clock.Advance(Generous.Timeout);
				await Assert.ThrowsAsync<MediaException>(() => running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
			}
			else
				await running;

			Assert.True(await File.ReadAllLinesAsync(told, TestContext.Current.CancellationToken) is ["library", var folder]
				&& folder.StartsWith(Path.GetTempPath(), StringComparison.Ordinal) && !Directory.Exists(folder));
		}
		finally
		{
			File.Delete(told);
		}
	}

	[Fact]
	public async Task ProgramThatIsMissingIsAnError()
	{
		var error = await Assert.ThrowsAsync<MediaException>(() => runner.RunAsync(
			new ProcessRequest("/nonexistent/yt-dlp", []), Generous, TestContext.Current.CancellationToken));

		Assert.StartsWith("yt-dlp could not be started", error.Message);
	}

	[Fact]
	public async Task StartedProgramIsReadWhileItRuns()
	{
		using var process = runner.Start(new ProcessRequest("sh", ["-c", "printf abc; echo bad >&2; exit 2"]), 1024);

		var output = await new StreamReader(process.Output, Encoding.UTF8).ReadToEndAsync(TestContext.Current.CancellationToken);

		Assert.Equal("abc", output);
		Assert.Equal(2, await process.Exited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal("bad\n", process.Error);
	}

	[Fact]
	public async Task DisposingAStartedProgramKillsIt()
	{
		var process = runner.Start(new ProcessRequest("sleep", ["60"]), 1024);
		var exited = process.Exited;

		process.Dispose();

		await exited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
	}

	[Fact]
	public async Task DisposingAProgramThatClosedItsErrorOutputKillsIt()
	{
		// With the error output at its end, the runner already waits for the exit when the program is disposed.
		var process = runner.Start(new ProcessRequest("sh", ["-c", "exec sleep 60 2>&-"]), 1024);
		var exited = process.Exited;
		await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

		process.Dispose();

		await exited.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
	}
}
