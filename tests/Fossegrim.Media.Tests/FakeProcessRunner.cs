using System.Collections.Immutable;
using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;

namespace Fossegrim.Media.Tests;

/// <summary>Starts nothing: remembers what it was asked to run and answers with what the test gives it.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
	private ImmutableList<(ProcessRequest Request, ProcessLimits? Limits)> runs = [];
	private ImmutableDictionary<string, Func<ProcessRequest, ProcessResult>> programs =
		ImmutableDictionary<string, Func<ProcessRequest, ProcessResult>>.Empty;

	/// <summary>Every program it was asked to run, in order; the limits are <c>null</c> for started ones.</summary>
	public IReadOnlyList<(ProcessRequest Request, ProcessLimits? Limits)> Runs => runs;

	/// <summary>The only program it was asked to run.</summary>
	public ProcessRequest Request => Assert.Single(runs).Request;

	/// <summary>What the next run returns.</summary>
	public Func<ProcessRequest, Task<ProcessResult>> Answer { get; set; } =
		_ => Task.FromResult(new ProcessResult(0, "", ""));

	/// <summary>What the next start returns.</summary>
	public Func<ProcessRequest, FakeRunningProcess> Started { get; set; } = _ => new FakeRunningProcess([]);

	/// <summary>Answers every run with recorded output.</summary>
	public void AnswerWith(string recordedOutput, int exitCode = 0, string recordedError = "") =>
		Answer = _ => Task.FromResult(new ProcessResult(exitCode, Recorded(recordedOutput), recordedError.Length == 0 ? "" : Recorded(recordedError)));

	/// <summary>
	/// From now on runs are answered by the programs that are installed; every other program cannot be started.
	/// </summary>
	/// <param name="fileName">The program, or a folder for every program in it.</param>
	public void Install(string fileName, Func<ProcessRequest, ProcessResult> program)
	{
		ImmutableInterlocked.Update(ref programs, all => all.SetItem(fileName, program));
		Answer = request => (programs.GetValueOrDefault(request.FileName)
			?? programs.FirstOrDefault(installed => request.FileName.StartsWith(installed.Key + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Value)
			is { } installed
			? Task.FromResult(installed(request))
			: throw new MediaException(MediaProblem.ToolFailed, $"{Path.GetFileName(request.FileName)} could not be started: No such file or directory");
	}

	/// <summary>A program that prints <paramref name="version"/> whatever it is asked.</summary>
	public void Install(string fileName, string version) => Install(fileName, _ => new ProcessResult(0, version, ""));

	public void Uninstall(string fileName) => ImmutableInterlocked.Update(ref programs, all => all.Remove(fileName));

	public Task<ProcessResult> RunAsync(ProcessRequest request, ProcessLimits limits, CancellationToken cancellationToken)
	{
		ImmutableInterlocked.Update(ref runs, all => all.Add((request, limits)));
		return Answer(request).WaitAsync(cancellationToken);
	}

	public IRunningProcess Start(ProcessRequest request, int maxErrorBytes)
	{
		ImmutableInterlocked.Update(ref runs, all => all.Add((request, null)));
		return Started(request);
	}

	/// <summary>The content of a file in <c>Recorded/</c>, or the text itself when there is no such file.</summary>
	public static string Recorded(string name)
	{
		var path = Path.Combine(AppContext.BaseDirectory, "Recorded", name);
		return File.Exists(path) ? File.ReadAllText(path) : name;
	}
}

/// <summary>A program that writes what it is given and then ends, unless it is told to hang after it.</summary>
internal sealed class FakeRunningProcess(byte[] output, int exitCode = 0, string error = "", bool hangs = false) : IRunningProcess
{
	private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Stream stream = hangs ? new HangingStream(output) : new MemoryStream(output);

	public Stream Output => stream;

	public Task<int> Exited => hangs ? exited.Task : Task.FromResult(exitCode);

	public string Error => error;

	public bool IsKilled { get; private set; }

	/// <summary>Completes once a read waits for more than the program wrote; only for one that hangs.</summary>
	public Task Waits => ((HangingStream)stream).Waits.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

	public void Dispose()
	{
		IsKilled = true;
		stream.Dispose();
		exited.TrySetResult(-1);
	}

	/// <summary>Has nothing more to read after what it was given, until it is disposed.</summary>
	private sealed class HangingStream(byte[] output) : Stream
	{
		private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource waits = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int position;

		public Task Waits => waits.Task;

		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

		public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

		public override int Read(Span<byte> buffer)
		{
			if (Given(buffer) is > 0 and var given)
				return given;
			waits.TrySetResult();
			closed.Task.Wait();
			return 0;
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			if (Given(buffer.Span) is > 0 and var given)
				return given;
			waits.TrySetResult();
			await closed.Task.WaitAsync(cancellationToken);
			return 0;
		}

		private int Given(Span<byte> buffer)
		{
			var count = Math.Min(buffer.Length, output.Length - position);
			output.AsSpan(position, count).CopyTo(buffer);
			position += count;
			return count;
		}

		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		protected override void Dispose(bool disposing)
		{
			closed.TrySetResult();
			base.Dispose(disposing);
		}
	}
}
