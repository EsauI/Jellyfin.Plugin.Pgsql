namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Progress of a running migration.
/// </summary>
/// <param name="Table">The table being copied.</param>
/// <param name="TablesDone">The number of tables already copied.</param>
/// <param name="TablesTotal">The number of tables to copy.</param>
/// <param name="RowsCopied">The number of rows copied so far in the current table.</param>
public sealed record MigrationProgress(string Table, int TablesDone, int TablesTotal, long RowsCopied);
