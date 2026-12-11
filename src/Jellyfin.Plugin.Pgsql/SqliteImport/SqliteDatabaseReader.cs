using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Reads the structure and the migration history of a SQLite database.
/// </summary>
internal static class SqliteDatabaseReader
{
    /// <summary>
    /// Reads <c>__EFMigrationsHistory</c>.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <returns>The migration ids with the product version that recorded them.</returns>
    public static IReadOnlyList<(string Id, string ProductVersion)> ReadHistory(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"MigrationId\", \"ProductVersion\" FROM \"__EFMigrationsHistory\"";
        var rows = new List<(string, string)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>
    /// Lists the tables that hold Jellyfin data: everything except SQLite's and EF's bookkeeping.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <returns>The table names.</returns>
    public static IReadOnlyList<string> ListDataTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' AND name NOT IN ('__EFMigrationsHistory', '__EFMigrationsLock') ORDER BY name";
        var names = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <summary>
    /// Lists the columns of a table.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="table">The table.</param>
    /// <returns>The column names.</returns>
    public static IReadOnlyList<string> ListColumns(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM pragma_table_info($table) ORDER BY cid";
        command.Parameters.AddWithValue("$table", table);
        var names = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <summary>
    /// Counts the rows of a table.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="table">The table.</param>
    /// <returns>The row count.</returns>
    public static long CountRows(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The identifier is quoted.
        command.CommandText = string.Create(CultureInfo.InvariantCulture, $"SELECT count(*) FROM {Quote(table)}");
#pragma warning restore CA2100
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Quotes an identifier for SQLite.
    /// </summary>
    /// <param name="identifier">The identifier.</param>
    /// <returns>The quoted identifier.</returns>
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", System.StringComparison.Ordinal) + "\"";
}
