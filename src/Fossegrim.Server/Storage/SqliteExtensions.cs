using Microsoft.Data.Sqlite;

namespace Fossegrim.Server.Storage;

internal static class SqliteExtensions
{
	/// <summary>Runs a statement and returns the number of changed rows.</summary>
	public static int Execute(this SqliteConnection connection, string sql, params ReadOnlySpan<(string Name, object Value)> parameters)
	{
		using var command = connection.CreateCommand(sql, parameters);
		return command.ExecuteNonQuery();
	}

	public static T Scalar<T>(this SqliteConnection connection, string sql)
	{
		using var command = connection.CreateCommand(sql, []);
		return (T)command.ExecuteScalar()!;
	}

	/// <summary>Returns the first row, or the default of <typeparamref name="T"/> when there is none.</summary>
	public static T? SingleOrDefault<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> read,
		params ReadOnlySpan<(string Name, object Value)> parameters)
	{
		using var command = connection.CreateCommand(sql, parameters);
		using var reader = command.ExecuteReader();
		return reader.Read() ? read(reader) : default;
	}

	public static List<T> ToList<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> read)
	{
		using var command = connection.CreateCommand(sql, []);
		using var reader = command.ExecuteReader();
		var rows = new List<T>();
		while (reader.Read())
			rows.Add(read(reader));
		return rows;
	}

	private static SqliteCommand CreateCommand(this SqliteConnection connection, string sql,
		ReadOnlySpan<(string Name, object Value)> parameters)
	{
		var command = connection.CreateCommand();
		command.CommandText = sql;
		foreach (var (name, value) in parameters)
			command.Parameters.AddWithValue(name, value);
		return command;
	}
}
