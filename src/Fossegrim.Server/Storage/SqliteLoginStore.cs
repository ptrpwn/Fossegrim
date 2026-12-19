using Fossegrim.Core.Logins;

namespace Fossegrim.Server.Storage;

internal sealed class SqliteLoginStore(Database database) : ILoginStore
{
	public Account? LoadAccount(AccountRole role)
	{
		using var connection = database.Open();
		return connection.SingleOrDefault("SELECT name, password_hash FROM accounts WHERE role = $role",
			row => new Account(role, row.GetString(0), row.GetString(1)), ("$role", role.ToString()));
	}

	public void Save(Account account)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		connection.Execute("INSERT OR REPLACE INTO accounts (role, name, password_hash) VALUES ($role, $name, $hash)",
			("$role", account.Role.ToString()), ("$name", account.Name), ("$hash", account.PasswordHash));
		connection.Execute("DELETE FROM logins WHERE role = $role", ("$role", account.Role.ToString()));
		transaction.Commit();
	}

	public void Add(string tokenHash, AccountRole role, DateTimeOffset now)
	{
		using var connection = database.Open();
		connection.Execute("INSERT INTO logins (token_hash, role, last_use) VALUES ($hash, $role, $now)",
			("$hash", tokenHash), ("$role", role.ToString()), ("$now", now.ToUnixTimeMilliseconds()));
	}

	public Login? Find(string tokenHash)
	{
		using var connection = database.Open();
		return connection.SingleOrDefault("SELECT role, last_use FROM logins WHERE token_hash = $hash",
			row => new Login(Enum.Parse<AccountRole>(row.GetString(0)), DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(1))), ("$hash", tokenHash));
	}

	public void SaveUse(string tokenHash, DateTimeOffset now)
	{
		using var connection = database.Open();
		connection.Execute("UPDATE logins SET last_use = $now WHERE token_hash = $hash",
			("$hash", tokenHash), ("$now", now.ToUnixTimeMilliseconds()));
	}

	public void Remove(string tokenHash)
	{
		using var connection = database.Open();
		connection.Execute("DELETE FROM logins WHERE token_hash = $hash", ("$hash", tokenHash));
	}

	public void RemoveUnusedSince(DateTimeOffset time)
	{
		using var connection = database.Open();
		connection.Execute("DELETE FROM logins WHERE last_use <= $time", ("$time", time.ToUnixTimeMilliseconds()));
	}
}
