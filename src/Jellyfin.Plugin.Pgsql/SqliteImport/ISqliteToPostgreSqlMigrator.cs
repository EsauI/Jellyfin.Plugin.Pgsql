using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Copies the data of Jellyfin's current SQLite database into a PostgreSQL database.
/// </summary>
public interface ISqliteToPostgreSqlMigrator
{
    /// <summary>
    /// Checks, without changing anything, whether the current SQLite database can be migrated into the target.
    /// </summary>
    /// <param name="connectionString">The target PostgreSQL connection string.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome of the checks.</returns>
    Task<MigrationPreflight> CheckAsync(string connectionString, CancellationToken cancellationToken);

    /// <summary>
    /// Migrates a snapshot of the SQLite database into the target and verifies every table; it does not switch Jellyfin.
    /// </summary>
    /// <param name="connectionString">The target PostgreSQL connection string.</param>
    /// <param name="progress">Optional progress receiver.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The per-table result.</returns>
    /// <exception cref="InvalidOperationException">The checks fail or the migration cannot be completed; SQLite is left untouched.</exception>
    Task<MigrationReport> MigrateAsync(string connectionString, IProgress<MigrationProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Gathers planner statistics for the whole target database.
    /// </summary>
    /// <param name="connectionString">The target PostgreSQL connection string.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the statistics are gathered.</returns>
    Task RefreshStatisticsAsync(string connectionString, CancellationToken cancellationToken);
}
