namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// A column of the PostgreSQL schema.
/// </summary>
/// <param name="Name">The column name.</param>
/// <param name="TypeName">The PostgreSQL type, as <c>regtype</c> prints it (for example <c>uuid</c> or <c>bigint[]</c>).</param>
internal sealed record PostgreSqlColumn(string Name, string TypeName);
