using Fossegrim.Core.Logins;
using Fossegrim.Server.Networking;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Hosting.Systemd;

namespace Fossegrim.Server;

/// <summary>
/// Once the server is reachable: tells the person who started it where, and gives them a password if there is none. A
/// service has nobody who reads this, and its output ends up in a log, where no password belongs.
/// </summary>
internal sealed partial class StartupMessage(
	LoginService logins, WebAddress address, IServer server, ConsoleOutput console, ILogger<StartupMessage> logger)
	: IHostedLifecycleService
{
	public Task StartedAsync(CancellationToken cancellationToken)
	{
		var port = server.Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault() is { } url
			? new Uri(url).Port
			: (int?)null;
		LogReachable(address.Url(port));
		if (SystemdHelpers.IsSystemdService())
		{
			if (!logins.HasPassword(AccountRole.Admin))
				LogNoPassword();
			return Task.CompletedTask;
		}
		console.WriteLine($"Fossegrim runs. Open {address.Url(port)} in a browser.");
		if (logins.HasPassword(AccountRole.Admin))
			return Task.CompletedTask;
		console.WriteLine($"Name:     {logins.NameOf(AccountRole.Admin)}");
		console.WriteLine($"Password: {logins.SetRandomPassword(AccountRole.Admin)}   It is shown only this once.");
		return Task.CompletedTask;
	}

	public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	[LoggerMessage(LogLevel.Information, "The web interface is at {Url}")]
	private partial void LogReachable(string url);

	[LoggerMessage(LogLevel.Warning, "Nobody can sign in to the web interface, because no password is set. Set one with: sudo fossegrim-server set-password")]
	private partial void LogNoPassword();
}
