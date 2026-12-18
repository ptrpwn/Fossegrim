using Fossegrim.Server.Installation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Fossegrim.Server.Tests;

/// <summary>
/// One run of the server program from its command line, in this process.
/// A server that starts stops again at once.
/// </summary>
internal sealed record CommandRun(int ExitCode, string Output, string Error)
{
	/// <param name="replaceServices">Replaces more of what is outside of the server.</param>
	/// <param name="input">What is piped into the program.</param>
	public static async Task<CommandRun> Start(string[] args, TimeProvider clock,
		Action<IServiceCollection>? replaceServices = null, string input = "")
	{
		using var output = new StringWriter();
		using var error = new StringWriter();
		var exitCode = await ServerProgram.RunAsync(args, new ConsoleInput(new StringReader(input)), output, error, services =>
		{
			services.Replace(ServiceDescriptor.Singleton(clock));
			new FakeTools().ReplaceIn(services, dataDirectory: null);
			// The tests may run as root, as in a container; the server would refuse to run.
			services.Replace(ServiceDescriptor.Singleton<IOperatingSystem>(new FakeOperatingSystem()));
			services.AddHostedService<StopAtOnce>();
			replaceServices?.Invoke(services);
		});
		return new CommandRun(exitCode, output.ToString(), error.ToString());
	}

	private sealed class StopAtOnce(IHostApplicationLifetime lifetime) : BackgroundService
	{
		protected override Task ExecuteAsync(CancellationToken stoppingToken)
		{
			lifetime.ApplicationStarted.Register(lifetime.StopApplication);
			return Task.CompletedTask;
		}
	}
}
