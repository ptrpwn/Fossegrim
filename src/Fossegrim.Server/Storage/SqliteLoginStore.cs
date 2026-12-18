using Fossegrim.Core.Logins;

namespace Fossegrim.Server.Storage;

internal sealed class SqliteLoginStore(Database database) : ILoginStore
{
	public string? LoadPasswordHash()
	{
		using var connection = database.Open();
		return connection.SingleOrDefault("SELECT hash FROM web_password", row => row.GetString(0));
	}

	public void SavePassword(string passwordHash)
	{
		using var connection = database.Open();
		using var transaction = connection.BeginTransaction();
		connection.Execute("INSERT OR REPLACE INTO web_password (id, hash) VALUES (1, $hash)", ("$hash", passwordHash));
		connection.Execute("DELETE FROM logins");
		transaction.Commit();
	}

	public void Add(string tokenHash, DateTimeOffset now)
	{
		using var connection = database.Open();
		connection.Execute("INSERT INTO logins (token_hash, last_use) VALUES ($hash, $now)",
			("$hash", tokenHash), ("$now", now.ToUnixTimeMilliseconds()));
	}

	public DateTimeOffset? LastUse(string tokenHash)
	{
		using var connection = database.Open();
		return connection.SingleOrDefault("SELECT last_use FROM logins WHERE token_hash = $hash",
			row => (DateTimeOffset?)DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(0)), ("$hash", tokenHash));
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
