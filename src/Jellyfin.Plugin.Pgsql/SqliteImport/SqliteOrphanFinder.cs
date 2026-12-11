using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Finds rows whose foreign keys point at missing rows, which SQLite may hold and PostgreSQL rejects.
/// </summary>
internal static class SqliteOrphanFinder
{
    private const int SampleSize = 5;

    /// <summary>
    /// Lists the orphan rows of a database.
    /// </summary>
    /// <param name="connection">An open connection to the SQLite snapshot.</param>
    /// <returns>One entry per table and foreign key that has orphan rows; empty when the data is consistent.</returns>
    public static IReadOnlyList<OrphanReference> Find(SqliteConnection connection)
    {
        var groups = new Dictionary<(string Table, string Parent, long ForeignKey), (long Count, List<long> Samples)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA foreign_key_check";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var key = (reader.GetString(0), reader.GetString(2), reader.GetInt64(3));
                groups.TryAdd(key, (0, []));
                var (count, samples) = groups[key];
                if (!reader.IsDBNull(1) && samples.Count < SampleSize)
                {
                    samples.Add(reader.GetInt64(1));
                }

                groups[key] = (count + 1, samples);
            }
        }

        return [.. groups
            .Select(group => new OrphanReference(group.Key.Table, ColumnsOf(connection, group.Key.Table, group.Key.ForeignKey), group.Key.Parent, group.Value.Count, group.Value.Samples))
            .OrderBy(orphan => orphan.Table, System.StringComparer.Ordinal)];
    }

    private static List<string> ColumnsOf(SqliteConnection connection, string table, long foreignKey)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"from\" FROM pragma_foreign_key_list($table) WHERE id = $id ORDER BY seq";
        command.Parameters.AddWithValue("$table", table);
        command.Parameters.AddWithValue("$id", foreignKey);
        var columns = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }
}
