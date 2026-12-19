namespace Fossegrim.Core.Logins;

/// <summary>Port: keeps the accounts of the web interface and who is signed in with them. No secret is kept in clear text.</summary>
public interface ILoginStore
{
	/// <summary><c>null</c> while the account has no password.</summary>
	Account? LoadAccount(AccountRole role);

	/// <summary>Replaces the account of this role and ends its logins, all or nothing. The other account stays as it is.</summary>
	void Save(Account account);

	void Add(string tokenHash, AccountRole role, DateTimeOffset now);

	/// <summary><c>null</c> when there is no such login.</summary>
	Login? Find(string tokenHash);

	void SaveUse(string tokenHash, DateTimeOffset now);

	void Remove(string tokenHash);

	void RemoveUnusedSince(DateTimeOffset time);
}

/// <summary>Who may sign in. There is one account of each role.</summary>
/// <param name="PasswordHash">Made by <see cref="Logins.PasswordHash"/>.</param>
public sealed record Account(AccountRole Role, string Name, string PasswordHash);

/// <param name="Role">The account that signed in.</param>
public sealed record Login(AccountRole Role, DateTimeOffset LastUse);

public enum AccountRole
{
	/// <summary>May do everything.</summary>
	Admin,

	/// <summary>May see the bots and control the music, and nothing else.</summary>
	Operator,
}
