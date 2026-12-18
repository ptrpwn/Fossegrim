using Fossegrim.Core.Settings;

namespace Fossegrim.Server.Logging;

/// <summary>Decides for every log entry whether it is written, so that the level can change while the server runs.</summary>
internal sealed class LogLevelFilter : ILogLevelSwitch
{
	// .NET logs parts of requests at lower levels, and so does the authentication on every request without a login.
	private static readonly string[] Framework = ["Microsoft.", "System.", typeof(LoginCookieHandler).FullName!];
	private const string Lifetime = "Microsoft.Hosting.Lifetime";

	private volatile int minimum = (int)LogLevel.Information;

	public void Set(ServerLogLevel level) => minimum = (int)(level switch
	{
		ServerLogLevel.Trace => LogLevel.Trace,
		ServerLogLevel.Debug => LogLevel.Debug,
		ServerLogLevel.Information => LogLevel.Information,
		ServerLogLevel.Warning => LogLevel.Warning,
		ServerLogLevel.Error => LogLevel.Error,
		ServerLogLevel.Critical => LogLevel.Critical,
		_ => throw new ArgumentOutOfRangeException(nameof(level), level, null),
	});

	/// <summary>Fits <see cref="LoggerFilterRule.Filter"/>.</summary>
	public bool IsEnabled(string? provider, string? category, LogLevel level)
	{
		var current = (LogLevel)minimum;
		if (IsFramework(category) && current < LogLevel.Warning)
			current = LogLevel.Warning;
		return level >= current && level != LogLevel.None;
	}

	private static bool IsFramework(string? category) =>
		category is not null && category != Lifetime && Framework.Any(prefix => category.StartsWith(prefix, StringComparison.Ordinal));
}
