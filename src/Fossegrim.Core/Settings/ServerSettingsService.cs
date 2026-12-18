namespace Fossegrim.Core.Settings;

/// <summary>Use cases: read and change the server settings. Only an admin may.</summary>
public sealed class ServerSettingsService(IServerSettingsStore store, ILogLevelSwitch logLevel, IMediaToolSwitch tools)
{
	private readonly Lock gate = new();

	/// <summary>Puts the stored settings that work at runtime into effect. Called once on start.</summary>
	public void Start()
	{
		lock (gate)
		{
			var settings = store.Load();
			logLevel.Set(settings.LogLevel);
			tools.ApplySettings(settings.Tools);
		}
	}

	public Result<ServerSettings> Read(Requester by) => by.IsAtLeast(RequesterRole.Admin) ? store.Load() : Refusal.Forbidden;

	/// <summary>Looks for the tools again now, and returns the tool settings it looked with.</summary>
	public async Task<Result<ToolSettings>> CheckTools(Requester by, CancellationToken cancellationToken)
	{
		if (!by.IsAtLeast(RequesterRole.Admin))
			return Refusal.Forbidden;
		await tools.CheckAsync(cancellationToken);
		return store.Load().Tools;
	}

	/// <summary>Returns the new settings. Two changes never run at the same time.</summary>
	public Result<ServerSettings> Change(ServerSettingsChange change, Requester by)
	{
		if (!by.IsAtLeast(RequesterRole.Admin))
			return Refusal.Forbidden;
		if (change.PlaylistLimit is < 1 or > ServerSettings.MaxPlaylistLimit)
			return Refusal.InvalidPlaylistLimit;
		if (change.Tools is { IsValid: false })
			return Refusal.InvalidToolPath;
		lock (gate)
		{
			var settings = change.AppliedTo(store.Load());
			store.Save(settings);
			logLevel.Set(settings.LogLevel);
			tools.ApplySettings(settings.Tools);
			return settings;
		}
	}
}

/// <summary>What changes of the server settings. <c>null</c> keeps what it is.</summary>
/// <param name="Tools">All tool settings at once.</param>
public sealed record ServerSettingsChange(
	ServerLogLevel? LogLevel = null, int? PlaylistLimit = null, ToolSettings? Tools = null,
	bool? NowPlayingMessage = null, Language? Language = null)
{
	internal ServerSettings AppliedTo(ServerSettings settings) => new(
		LogLevel ?? settings.LogLevel,
		PlaylistLimit ?? settings.PlaylistLimit,
		Tools ?? settings.Tools,
		NowPlayingMessage ?? settings.NowPlayingMessage,
		Language ?? settings.Language);
}
