namespace Fossegrim.Core;

/// <summary>Who asks for something, whatever way the request came in.</summary>
/// <param name="Id">Stays the same when the name changes.</param>
public sealed record Requester(string Id, string Name, RequesterRole Role)
{
	/// <summary>Whether the role of the requester allows what needs at least this role.</summary>
	public bool IsAtLeast(RequesterRole minimum) => Role >= minimum;

	/// <summary>
	/// Why a TeamSpeak user may do no more than ask what plays, whatever the role allows; <c>null</c> when the role
	/// decides alone.
	/// </summary>
	public Refusal? Restriction { get; init; }
}

/// <summary>Ordered: a higher role may do everything a lower one may.</summary>
public enum RequesterRole
{
	/// <summary>A TeamSpeak user who is not a DJ: may add to the queue if allowed, and skip or remove own items.</summary>
	Listener,

	/// <summary>A TeamSpeak user who may control the music.</summary>
	DJ,

	/// <summary>Signed in to the web interface as operator: sees the bots there and controls the music, but changes no settings.</summary>
	Operator,

	/// <summary>Signed in to the web interface as admin.</summary>
	Admin,
}
