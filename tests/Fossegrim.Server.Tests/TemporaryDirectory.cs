namespace Fossegrim.Server.Tests;

/// <summary>A fresh directory of a test, deleted with all in it at the end.</summary>
internal sealed class TemporaryDirectory : IDisposable
{
	private const int Attempts = 10;
	private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

	private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("fossegrim-test-");

	/// <summary>A path inside the temporary directory that does not exist yet.</summary>
	public string NewPath(string name) => Path.Combine(directory.FullName, name);

	/// <summary>
	/// Windows refuses to delete a file that is open, also for a moment after the server closed it when a virus scanner or
	/// the indexer looks at it. So the delete is tried a few times. A file that stays open is named in the failure, with
	/// how long it was waited for.
	/// </summary>
	public void Dispose()
	{
		for (var attempt = 1; ; attempt++)
		{
			try
			{
				directory.Delete(recursive: true);
				return;
			}
			catch (DirectoryNotFoundException)
			{
				// What was left went with the attempt before.
				return;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				if (attempt == Attempts)
					throw new IOException(
						$"The temporary directory could not be deleted within {(Attempts - 1) * Pause.TotalSeconds:0.#} s: {e.Message}", e);
				Thread.Sleep(Pause);
			}
		}
	}
}
