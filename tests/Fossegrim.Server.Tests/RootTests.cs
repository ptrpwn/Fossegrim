using Fossegrim.Server.Installation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fossegrim.Server.Tests;

public sealed class RootTests : ServerTest
{
	[Fact]
	public async Task ServerDoesNotStartAsRoot()
	{
		var system = new FakeOperatingSystem { IsRoot = true };

		var run = await CommandRun.Start(["--data-dir", DataDirectory], Clock,
			services => services.Replace(ServiceDescriptor.Singleton<IOperatingSystem>(system)));

		Assert.Equal(1, run.ExitCode);
		Assert.Contains("does not run as root", run.Error);
		Assert.False(Directory.Exists(DataDirectory));
	}
}
