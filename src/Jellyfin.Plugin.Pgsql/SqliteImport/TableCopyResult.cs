using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// The row counts of one copied table.
/// </summary>
/// <param name="Table">The table name.</param>
/// <param name="SourceRows">The rows in the SQLite snapshot.</param>
/// <param name="TargetRows">The rows in PostgreSQL after the copy.</param>
public sealed record TableCopyResult(
    [property: JsonPropertyName("table")] string Table,
    [property: JsonPropertyName("sourceRows")] long SourceRows,
    [property: JsonPropertyName("targetRows")] long TargetRows);
