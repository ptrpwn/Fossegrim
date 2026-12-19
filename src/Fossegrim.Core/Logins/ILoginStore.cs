namespace Fossegrim.Core.Logins;

/// <summary>Port: keeps the account of the web interface and who is signed in with it. No secret is kept in clear text.</summary>
public interface ILoginStore
{
	/// <summary><c>null</c> while no password is set.</summary>
	Account? LoadAccount();

	/// <summary>Replaces the account and ends all logins, all or nothing.</summary>
	void Save(Account account);

	void Add(string tokenHash, DateTimeOffset now);

	/// <summary>When the login was used last; <c>null</c> when there is no such login.</summary>
	DateTimeOffset? LastUse(string tokenHash);

	void SaveUse(string tokenHash, DateTimeOffset now);

	void Remove(string tokenHash);

	void RemoveUnusedSince(DateTimeOffset time);
}

/// <summary>Who may sign in. There is one account.</summary>
/// <param name="PasswordHash">Made by <see cref="Logins.PasswordHash"/>.</param>
public sealed record Account(string Name, string PasswordHash);
