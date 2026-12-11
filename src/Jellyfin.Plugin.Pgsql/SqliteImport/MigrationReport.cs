using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// The verified result of a completed migration.
/// </summary>
/// <param name="Tables">The row counts per table in the snapshot and in PostgreSQL.</param>
/// <param name="Duration">How long the migration took.</param>
public sealed record MigrationReport(IReadOnlyList<TableCopyResult> Tables, TimeSpan Duration);
