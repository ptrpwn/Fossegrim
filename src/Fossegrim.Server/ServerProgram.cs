using System.Net.Security;
using System.Net.Sockets;
using Fossegrim.Core;
using Fossegrim.Core.Bots;
using Fossegrim.Core.Logins;
using Fossegrim.Core.Media;
using Fossegrim.Media;
using Fossegrim.Media.Processes;
using Fossegrim.Media.Tools;
using Fossegrim.Core.Settings;
using Fossegrim.Server.Api;
using Fossegrim.Server.Chat;
using Fossegrim.Server.Configuration;
using Fossegrim.Server.Events;
using Fossegrim.Server.Installation;
using Fossegrim.Server.Logging;
using Fossegrim.Server.Networking;
using Fossegrim.Server.Storage;
using Fossegrim.Server.Web;
using Fossegrim.TeamSpeak;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Fossegrim.Server;

/// <summary>Composition root: the one place where all parts are created and wired together.</summary>
internal static partial class ServerProgram
{
	/// <summary>Far more than any request of the pages. Also anyone who is not signed in can send some.</summary>
	private const int MaxRequestBytes = 256 * 1024;

	/// <param name="replaceServices">Lets tests replace what is outside of the server.</param>
	public static async Task<int> RunAsync(string[] args, ConsoleInput input, TextWriter output, TextWriter error,
		Action<IServiceCollection>? replaceServices = null)
	{
		if (!CommandLine.TryParse(args, Environment.IsPrivilegedProcess, out var commandLine, out var problem))
		{
			await error.WriteLineAsync(problem);
			await error.WriteLineAsync(CommandLine.Usage);
			return 2;
		}

		try
		{
			switch (commandLine.Command)
			{
			case ServerCommand.Help:
				await output.WriteLineAsync(CommandLine.Usage);
				return 0;

			case ServerCommand.Version:
				await output.WriteLineAsync(ServerVersion.Text);
				return 0;

			case ServerCommand.SetPassword:
				await using (var app = CreateApp(commandLine.ConfigurationArguments, output, replaceServices))
				{
					ActivatorUtilities.CreateInstance<SetPasswordCommand>(app.Services, commandLine.Account, input).Run();
				}
				return 0;

			case ServerCommand.InstallService:
				await InstallService(commandLine, output, replaceServices);
				return 0;

			default:
				await using (var app = CreateApp(commandLine.ConfigurationArguments, output, replaceServices))
				{
					if (app.Services.GetRequiredService<IOperatingSystem>().IsRoot)
						throw new CommandException(
							"Fossegrim does not run as root. Start it as a normal user, or install it as a service with install-service.");
					Prepare(app);
					await Run(app);
				}
				return 0;
			}
		}
		catch (Exception e) when (e is CommandException or IOException or UnauthorizedAccessException or SqliteException)
		{
			await error.WriteLineAsync(e.Message);
			return 1;
		}
	}

	/// <summary>
	/// Without options, an update goes on with those of the installed service. Otherwise it would come back without HTTPS, at
	/// another port or with other data, just because someone did not type them again.
	/// </summary>
	private static async Task InstallService(CommandLine commandLine, TextWriter output, Action<IServiceCollection>? replaceServices)
	{
		IReadOnlyList<string> kept = [];
		if (!commandLine.HasOptions)
		{
			await using var before = CreateApp(commandLine.ConfigurationArguments, output, replaceServices);
			if (before.Services.GetRequiredService<IOperatingSystem>().ReadFile(SystemdUnit.FilePath) is { } unit)
				kept = SystemdUnit.OptionsIn(unit);
		}
		if (kept.Count > 0)
			commandLine = CommandLine.TryParse(["install-service", .. kept], isRoot: true, out var same, out var problem)
				&& same.Command == ServerCommand.InstallService
					? same
					: throw new CommandException($"The options of the installed service cannot be kept. {problem}\n"
						+ $"Give the ones you want, for example: --data-dir {ServerOptions.ServiceDataDirectory}");

		await using var app = CreateApp(commandLine.ConfigurationArguments, output, replaceServices);
		ActivatorUtilities.CreateInstance<ServiceInstaller>(app.Services).Install();
		if (kept.Count > 0)
			await output.WriteLineAsync($"The options are the same as before: {string.Join(' ', kept)}");
	}

	/// <summary>Has to run before the server is started.</summary>
	public static void Prepare(WebApplication app)
	{
		app.Services.GetRequiredService<DataDirectory>().Create();
		app.Services.GetRequiredService<Database>().Migrate();
		app.Services.GetRequiredService<ServerSettingsService>().Start();
		app.Services.GetRequiredService<LogFileProvider>().Start();
		app.Services.GetRequiredService<TeamSpeakLogging>().Start();
		var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Fossegrim.Server");
		LogStart(logger, ServerVersion.Text, app.Services.GetRequiredService<DataDirectory>().Path);
		Listen(app);
	}

	private static async Task Run(WebApplication app)
	{
		// Once it has failed, the app is disposed.
		var options = app.Services.GetRequiredService<ServerOptions>();
		try
		{
			await app.RunAsync();
		}
		catch (SocketException e)
		{
			throw new CommandException(
				$"Cannot listen on {options.Listen?.ToString() ?? $"port {ServerOptions.DefaultPort}"}: {e.Message}");
		}
	}

	public static WebApplication CreateApp(string[] configurationArguments, TextWriter output,
		Action<IServiceCollection>? replaceServices = null)
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions
		{
			Args = configurationArguments,
			// Read appsettings.json from next to the program, not from wherever it was started.
			ContentRootPath = AppContext.BaseDirectory,
		});
		AddLogging(builder);
		// Does nothing unless systemd has started the server.
		builder.Services.AddSystemd();
		var options = ServerOptions.Read(builder.Configuration);
		ListenOnlyWhereTold(builder.WebHost);

		var services = builder.Services;
		services.AddSingleton(TimeProvider.System);
		services.AddSingleton(new ConsoleOutput(output));
		services.AddSingleton(options);
		AddCore(services);
		AddStorage(services);
		AddTeamSpeak(services);
		AddMedia(services);
		AddApi(services);
		services.AddSingleton<WebAddress>();
		services.AddSingleton<ServerCertificate>();
		services.AddSingleton<GivenCertificate>();
		services.AddSingleton<IMachineAddress, MachineAddress>();
		services.AddSingleton<IBotErrorReport, BotErrorLog>();
		services.AddHostedService<BotHost>();
		services.AddSingleton<IChatTexts, ChatTexts>();
		services.AddHostedService<ChatCommands>();
		services.AddHostedService<StartupMessage>();
		services.AddSingleton<IOperatingSystem, HostOperatingSystem>();
		replaceServices?.Invoke(services);

		var app = builder.Build();
		// A reverse proxy on this machine tells who asks, and whether over HTTPS. Nobody else is believed.
		app.UseForwardedHeaders(new ForwardedHeadersOptions
		{
			ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
		});
		app.UseRequestLogging();
		app.UseSecurityHeaders();
		UseProblemDetails(app);
		app.UseOwnPagesOnly();
		app.UseAuthentication();
		app.UseAuthorization();

		var api = app.MapGroup("/api/v1");
		api.MapStatus();
		api.MapLogin();
		api.MapServerSettings();
		api.MapBots();
		api.MapEvents();
		app.MapWebFiles();
		return app;
	}

	/// <summary>
	/// Console and files, with the level of the server settings. The rules of .NET's configuration do not count, so that
	/// nothing can turn on the logs that would show parts of requests.
	/// </summary>
	private static void AddLogging(WebApplicationBuilder builder)
	{
		var level = new LogLevelFilter();
		builder.Logging.ClearProviders();
		builder.Logging.AddConsole();
		builder.Services.AddSingleton<LogFileProvider>();
		builder.Services.AddSingleton<ILoggerProvider>(services => services.GetRequiredService<LogFileProvider>());
		builder.Services.AddSingleton<ILogLevelSwitch>(level);
		builder.Services.PostConfigure<LoggerFilterOptions>(options =>
		{
			options.Rules.Clear();
			options.MinLevel = LogLevel.Trace;
			options.Rules.Add(new LoggerFilterRule(null, null, null, level.IsEnabled));
		});
	}

	/// <summary>No other way to configure addresses in ASP.NET Core may open the server to the network.</summary>
	private static void ListenOnlyWhereTold(ConfigureWebHostBuilder webHost)
	{
		webHost.PreferHostingUrls(false);
		// Replaces the endpoints from the "Kestrel" section of the configuration.
		webHost.ConfigureKestrel(kestrel =>
		{
			kestrel.Configure();
			kestrel.Limits.MaxRequestBodySize = MaxRequestBytes;
		});
	}

	private static void Listen(WebApplication app)
	{
		var options = app.Services.GetRequiredService<ServerOptions>();
		var kestrel = app.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;
		var given = options.Certificate is null ? null : app.Services.GetRequiredService<GivenCertificate>();
		// Tells now, and not only the first visitor, when it cannot be used.
		_ = given?.Current;
		if (options.Https && given is null)
			app.Services.GetRequiredService<ServerCertificate>().CreateIfMissing();
		if (options.Listen is { } address)
			kestrel.Listen(address, Configure);
		else
			kestrel.ListenAnyIP(ServerOptions.DefaultPort, Configure);

		void Configure(ListenOptions endpoint)
		{
			if (!options.Https)
				return;
			// No HTTP/3, which would also need the port for UDP.
			endpoint.Protocols = HttpProtocols.Http1AndHttp2;
			if (given is null)
				endpoint.UseHttps(app.Services.GetRequiredService<ServerCertificate>().Certificate);
			else
				endpoint.UseHttps(new TlsHandshakeCallbackOptions
				{
					OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificateContext = given.Current }),
				});
		}
	}

	/// <summary>
	/// Every error without a body gets Problem Details. ASP.NET Core's defaults would answer in plain text
	/// to a client that does not ask for JSON.
	/// </summary>
	private static void UseProblemDetails(WebApplication app)
	{
		app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = WriteProblem });
		app.UseStatusCodePages(context => WriteProblem(context.HttpContext));

		static Task WriteProblem(HttpContext context) =>
			TypedResults.Problem(statusCode: context.Response.StatusCode).ExecuteAsync(context);
	}

	private static void AddCore(IServiceCollection services)
	{
		services.AddSingleton<LoginService>();
		services.AddSingleton<ServerSettingsService>();
		services.AddSingleton<MediaSources>();
		services.AddSingleton<BotManager>();
		services.AddSingleton<BotService>();
	}

	private static void AddStorage(IServiceCollection services)
	{
		services.AddSingleton<DataDirectory>();
		services.AddSingleton<Database>();
		services.AddSingleton<ILoginStore, SqliteLoginStore>();
		services.AddSingleton<IServerSettingsStore, SqliteServerSettingsStore>();
		services.AddSingleton<SecretFiles>();
		services.AddSingleton<IBotStore, SqliteBotStore>();
		services.AddSingleton<IBotSecretStore, FileBotSecretStore>();
	}

	private static void AddTeamSpeak(IServiceCollection services)
	{
		services.AddSingleton<IVoiceConnectionFactory, TeamSpeakConnectionFactory>();
		services.AddSingleton<IVoiceIdentities, TeamSpeakIdentities>();
		services.AddSingleton<TeamSpeakLogging>();
	}

	private static void AddMedia(IServiceCollection services)
	{
		services.AddSingleton<IProcessRunner, ProcessRunner>();
		services.AddSingleton(new MediaTools());
		services.AddSingleton<ISearchPath, SystemSearchPath>();
		services.AddSingleton(provider => new GitHubReleases(new SocketsHttpHandler(), provider.GetRequiredService<TimeProvider>()));
		services.AddSingleton(provider => ManagedYtDlp.OnThisMachine(provider.GetRequiredService<DataDirectory>().ToolsDirectory));
		services.AddSingleton<ToolManager>();
		services.AddSingleton<IMediaToolSwitch>(provider => provider.GetRequiredService<ToolManager>());
		services.AddHostedService<ToolChecks>();
		services.AddSingleton<IMediaSource, YoutubeSource>();
		services.AddSingleton<IAudioSourceFactory, FfmpegAudioSourceFactory>();
	}

	private static void AddApi(IServiceCollection services)
	{
		// Same answer to a malformed request in every environment.
		services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
		// A null where a request has to have something makes it malformed, too.
		services.ConfigureHttpJsonOptions(options => options.SerializerOptions.RespectNullableAnnotations = true);

		services
			.AddAuthentication(LoginCookieHandler.SchemeName)
			.AddScheme<AuthenticationSchemeOptions, LoginCookieHandler>(LoginCookieHandler.SchemeName, null);
		// Every request needs a login unless its endpoint explicitly allows anonymous access.
		// This also covers paths that do not exist.
		services.AddAuthorizationBuilder().SetFallbackPolicy(
			new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
		services.AddSingleton<EventStream>();
		services.AddSingleton<IBotEventSink>(provider => provider.GetRequiredService<EventStream>());
	}

	[LoggerMessage(LogLevel.Information, "Fossegrim {Version} starts with its data in {DataDirectory}")]
	private static partial void LogStart(ILogger logger, string version, string dataDirectory);
}
