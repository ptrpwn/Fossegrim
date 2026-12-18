namespace Fossegrim.Core.Logins;

/// <summary>Port: keeps the password of the web interface and who is signed in with it. Nothing is kept in clear text.</summary>
public interface ILoginStore
{
	/// <summary>The hash of the password; <c>null</c> while none is set.</summary>
	string? LoadPasswordHash();

	/// <summary>Replaces the password and ends all logins, all or nothing.</summary>
	void SavePassword(string passwordHash);

	void Add(string tokenHash, DateTimeOffset now);

	/// <summary>When the login was used last; <c>null</c> when there is no such login.</summary>
	DateTimeOffset? LastUse(string tokenHash);

	void SaveUse(string tokenHash, DateTimeOffset now);

	void Remove(string tokenHash);

	void RemoveUnusedSince(DateTimeOffset time);
}
