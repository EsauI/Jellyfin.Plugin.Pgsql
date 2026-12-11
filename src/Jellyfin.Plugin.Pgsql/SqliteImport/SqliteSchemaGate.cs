using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Accepts only a SQLite database whose last EF migration is the one this plugin version supports.
/// </summary>
internal static class SqliteSchemaGate
{
    /// <summary>
    /// The last SQLite EF migration this plugin version can migrate (Jellyfin 12.4); it moves with the baseline migration.
    /// </summary>
    public const string SupportedMigrationId = "20261002210711_MakeOwnerIdIndexesPartial";

    /// <summary>
    /// Checks a history: no id may come after the supported migration unless the running Jellyfin knows it, and the last EF
    /// migration must be the supported one.
    /// </summary>
    /// <param name="historyIds">Every migration id of the SQLite history.</param>
    /// <param name="efMigrationIds">The ids of the SQLite provider's EF migrations.</param>
    /// <param name="codeMigrationIds">The ids of Jellyfin's code migrations.</param>
    /// <param name="lastMigrationId">The last EF migration of the history, when there is one.</param>
    /// <returns>The reason the database cannot be migrated, or <see langword="null"/> when it can.</returns>
    public static string? Evaluate(IEnumerable<string> historyIds, IReadOnlySet<string> efMigrationIds, IReadOnlySet<string> codeMigrationIds, out string? lastMigrationId)
    {
        ArgumentNullException.ThrowIfNull(historyIds);
        ArgumentNullException.ThrowIfNull(efMigrationIds);
        ArgumentNullException.ThrowIfNull(codeMigrationIds);

        var history = historyIds.ToList();
        lastMigrationId = history.Where(efMigrationIds.Contains).Order(StringComparer.Ordinal).LastOrDefault();

        // Jellyfin keeps the rows of code migrations it later removed or re-dated; only ids after the supported one come from a newer Jellyfin.
        var unknown = history
            .Where(id => !efMigrationIds.Contains(id) && !codeMigrationIds.Contains(id) && string.CompareOrdinal(id, SupportedMigrationId) > 0)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (unknown.Count > 0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"The SQLite database records migrations this Jellyfin does not know ({string.Join(", ", unknown)}); it was probably upgraded by a newer Jellyfin. This version of the plugin migrates {SupportedMigrationId}. Start the Jellyfin version that wrote jellyfin.db with a matching plugin version, or restore a backup made by this Jellyfin.");
        }

        if (lastMigrationId is null)
        {
            return "The SQLite database records no Jellyfin schema migration, so it is not a Jellyfin database this plugin can read.";
        }

        var comparison = string.CompareOrdinal(lastMigrationId, SupportedMigrationId);
        if (comparison == 0)
        {
            return null;
        }

        var advice = comparison < 0
            ? "Start the Jellyfin version this plugin is built for once, so that it upgrades jellyfin.db, then try again."
            : "Install a version of this plugin that supports it, then try again.";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"The SQLite database is at schema version {lastMigrationId}, but this version of the plugin migrates {SupportedMigrationId}. {advice}");
    }
}
