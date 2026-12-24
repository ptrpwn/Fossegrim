using System.Collections.Immutable;
using Fossegrim.Core.Media;
using Fossegrim.Media.Processes;
using Fossegrim.Media.Tests;
using Fossegrim.Media.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fossegrim.Server.Tests;

/// <summary>
/// The programs of the machine and GitHub, for a server that must run none and download nothing. At first no program
/// is installed and GitHub cannot be reached.
/// </summary>
internal sealed class FakeTools : IProcessRunner, ISearchPath
{
	/// <summary>The official program that the server picks on every machine, so that tests do the same everywhere.</summary>
	private static readonly YtDlpArchive Official = new(FakeGitHub.Archive, FakeGitHub.Program);

	private ImmutableDictionary<string, Func<ProcessRequest, ProcessResult>> programs =
		ImmutableDictionary<string, Func<ProcessRequest, ProcessResult>>.Empty;
	private ImmutableList<ProcessRequest> runs = [];

	public FakeGitHub GitHub { get; } = new();

	/// <summary>Every program the server ran, in order.</summary>
	public IReadOnlyList<ProcessRequest> Runs => runs;

	/// <summary>Puts a program on the search path that prints <paramref name="output"/>.</summary>
	/// <returns>Its path.</returns>
	public string Install(string name, string output) => Install(name, _ => new ProcessResult(0, output, ""));

	/// <inheritdoc cref="Install(string, string)"/>
	public string Install(string name, Func<ProcessRequest, ProcessResult> program)
	{
		var path = FakeSearchPathOf(name);
		InstallAt(path, program);
		return path;
	}

	/// <summary>A program at a path that is not on the search path, or every program in a folder.</summary>
	public void InstallAt(string path, Func<ProcessRequest, ProcessResult> program) =>
		ImmutableInterlocked.Update(ref programs, all => all.SetItem(path, program));

	public static string FakeSearchPathOf(string name) => $"/usr/bin/{name}";

	public string? Find(string program) => programs.ContainsKey(FakeSearchPathOf(program)) ? FakeSearchPathOf(program) : null;

	public Task<ProcessResult> RunAsync(ProcessRequest request, ProcessLimits limits, CancellationToken cancellationToken)
	{
		ImmutableInterlocked.Update(ref runs, all => all.Add(request));
		var installed = programs.GetValueOrDefault(request.FileName)
			?? programs.FirstOrDefault(program => request.FileName.StartsWith(program.Key + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Value;
		return installed is not null
			? Task.FromResult(installed(request))
			: Task.FromException<ProcessResult>(new MediaException(MediaProblem.ToolFailed, $"{Path.GetFileName(request.FileName)} could not be started: No such file or directory"));
	}

	public IRunningProcess Start(ProcessRequest request, int maxErrorBytes) =>
		throw new MediaException(MediaProblem.ToolFailed, $"{Path.GetFileName(request.FileName)} could not be started: No such file or directory");

	/// <summary>Puts these fakes in place of what the server would run and download.</summary>
	/// <param name="dataDirectory">Where the server keeps its own yt-dlp; <c>null</c> when it shall not download one.</param>
	public void ReplaceIn(IServiceCollection services, string? dataDirectory)
	{
		services.Replace(ServiceDescriptor.Singleton<IProcessRunner>(this));
		services.Replace(ServiceDescriptor.Singleton<ISearchPath>(this));
		services.Replace(ServiceDescriptor.Singleton(provider =>
			new GitHubReleases(GitHub, provider.GetRequiredService<TimeProvider>())));
		if (dataDirectory is not null)
			services.Replace(ServiceDescriptor.Singleton(new ManagedYtDlp(Path.Combine(dataDirectory, "tools"), Official)));
	}
}
