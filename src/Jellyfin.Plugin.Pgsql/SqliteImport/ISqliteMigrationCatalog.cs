using System.Collections.Generic;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// The migration ids the running Jellyfin knows, to tell schema migrations from code migrations in <c>__EFMigrationsHistory</c>.
/// </summary>
public interface ISqliteMigrationCatalog
{
    /// <summary>
    /// Gets the ids of the EF migrations that the running Jellyfin's SQLite provider knows.
    /// </summary>
    /// <returns>The ids, or <see langword="null"/> when the SQLite provider cannot be inspected.</returns>
    IReadOnlySet<string>? GetSqliteEfMigrationIds();

    /// <summary>
    /// Gets the ids of the code migrations that the running Jellyfin knows.
    /// </summary>
    /// <returns>The ids, or <see langword="null"/> when the server cannot be inspected.</returns>
    IReadOnlySet<string>? GetCodeMigrationIds();
}
