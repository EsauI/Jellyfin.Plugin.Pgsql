using System.Collections.Generic;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// The outcome of the checks that run before a migration.
/// </summary>
/// <param name="CanMigrate">Whether the migration can start.</param>
/// <param name="Problems">Human-readable reasons that block the migration; empty when it can start.</param>
/// <param name="SqliteSchemaVersion">The last EF migration applied to the SQLite database, when readable.</param>
/// <param name="SupportedSchemaVersion">The SQLite schema version this plugin version can migrate.</param>
public sealed record MigrationPreflight(bool CanMigrate, IReadOnlyList<string> Problems, string? SqliteSchemaVersion, string SupportedSchemaVersion);
