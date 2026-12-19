using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Json;
using Fossegrim.Contracts;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Logins;
using Fossegrim.Core.Media;
using Fossegrim.Server.Events;
using Fossegrim.Server.Installation;
using Fossegrim.Server.Logging;
using Fossegrim.Server.Networking;
using Fossegrim.Server.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using TSLib.Testing;
using AccountRole = Fossegrim.Core.Logins.AccountRole;

namespace Fossegrim.Server.Tests;

/// <summary>
/// The main test seam: the real server in memory, with fakes for everything outside and a fake clock.
/// Storage is real SQLite. Several servers can run on the same data directory one after the other.
/// </summary>
internal sealed class InMemoryServer(string dataDirectory, FakeTimeProvider clock) : WebApplicationFactory<Program>
{
	private readonly StringWriter output = new();

	/// <summary>The voice servers the bots connect to.</summary>
	public FakeVoice Voice { get; } = new();

	/// <summary>Where the bots find their tracks and audio.</summary>
	public FakeMedia Media { get; } = new();

	/// <summary>The programs of the machine and GitHub.</summary>
	public FakeTools Tools { get; } = new();

	/// <summary>Whether links are resolved by the real YouTube source, with yt-dlp from <see cref="Tools"/>.</summary>
	public bool RealMedia { get; init; }

	/// <summary>The events of the bots as the core publishes them.</summary>
	public ObservedBotEvents BotEvents { get; } = new();

	/// <summary>Whether the bots connect through the real TeamSpeak adapter instead of <see cref="Voice"/>.</summary>
	public bool RealVoice { get; init; }

	/// <summary>Everything the server logged, with every value each entry carries.</summary>
	public RecordingLoggerProvider Logs { get; } = new();

	/// <summary>Everything the server printed to the console.</summary>
	public string Output => output.ToString();

	/// <summary>A client that nobody signed in. It sends what the own pages send.</summary>
	public HttpClient CreatePageClient()
	{
		var client = CreateClient();
		client.DefaultRequestHeaders.Add(OwnPagesOnly.Header, "1");
		return client;
	}

	/// <summary>A client with a login of its own, without the slow way over the password.</summary>
	public HttpClient CreateSignedInClient(AccountRole role = AccountRole.Admin)
	{
		var client = CreatePageClient();
		client.DefaultRequestHeaders.Add("Cookie", $"fossegrim_login={NewLogin(role)}");
		return client;
	}

	/// <summary>The token of a new login.</summary>
	public string NewLogin(AccountRole role = AccountRole.Admin)
	{
		StartServer();
		var token = Guid.NewGuid().ToString("N");
		Services.GetRequiredService<ILoginStore>().Add(
			Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), role, clock.GetUtcNow());
		return token;
	}

	/// <summary>Sets a password of the web interface, as set-password does.</summary>
	public void SetPassword(string password, AccountRole role = AccountRole.Admin) =>
		Assert.True(Services.GetRequiredService<LoginService>().SetPassword(role, password));

	public static Task<HttpResponseMessage> SignIn(HttpClient client, string? password, string? name = LoginService.FirstName) =>
		client.PostAsJsonAsync("/api/v1/login", new { name, password }, TestContext.Current.CancellationToken);

	/// <summary>The status once the first check of the tools has ended.</summary>
	public Task<ServerStatus> CheckedStatus() => Eventually.Until(Status, status => status.Tools.YtDlp.State != ToolState.Checking);

	public async Task<ServerStatus> Status()
	{
		using var client = CreateSignedInClient();
		var status = await client.GetFromJsonAsync<ServerStatus>("/api/v1/server/status", TestContext.Current.CancellationToken);
		return status!;
	}

	/// <summary>How long disposing waits for the server to close its log.</summary>
	private static readonly TimeSpan ClosePatience = TimeSpan.FromSeconds(10);

	/// <summary>The log of the started server.</summary>
	private LogFileProvider? log;

	protected override IHost CreateHost(IHostBuilder builder)
	{
		var host = base.CreateHost(builder);
		log = host.Services.GetRequiredService<LogFileProvider>();
		return host;
	}

	/// <summary>
	/// Returns once the server has closed its log, which it does as one of the last things. The entry point of the server
	/// runs as well and disposes the same host once it has stopped. When it gets there first, disposing the factory returns
	/// at once, while the server still closes its files on the thread of the entry point.
	/// </summary>
	public override async ValueTask DisposeAsync()
	{
		await base.DisposeAsync();
		if (log is not null)
			await log.Closed.WaitAsync(ClosePatience).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		builder.UseSetting("Fossegrim:DataDir", dataDirectory);
		builder.ConfigureTestServices(services =>
		{
			services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
			if (!RealVoice)
				services.Replace(ServiceDescriptor.Singleton<IVoiceConnectionFactory>(Voice));
			Tools.ReplaceIn(services, dataDirectory);
			if (!RealMedia)
			{
				services.RemoveAll<IMediaSource>();
				services.AddSingleton<IMediaSource>(Media);
				services.RemoveAll<IAudioSourceFactory>();
				services.AddSingleton<IAudioSourceFactory>(Media);
			}
			services.Replace(ServiceDescriptor.Singleton<IBotEventSink>(provider =>
				BotEvents.Before(provider.GetRequiredService<EventStream>())));
			services.AddSingleton<ILoggerProvider>(Logs);
			services.Replace(ServiceDescriptor.Singleton(new ConsoleOutput(output)));
			services.Replace(ServiceDescriptor.Singleton<IMachineAddress>(new FakeMachineAddress()));
			// The tests may run as root, as in a container; the server would refuse to run.
			services.Replace(ServiceDescriptor.Singleton<IOperatingSystem>(new FakeOperatingSystem()));
		});
	}

	private sealed class FakeMachineAddress : IMachineAddress
	{
		public string Find() => "192.0.2.7";
	}
}
