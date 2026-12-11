using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Where the migration run is.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MigrationState
{
    /// <summary>No migration has run since the server started.</summary>
    Idle,

    /// <summary>A migration is running.</summary>
    Running,

    /// <summary>The data was copied, verified and Jellyfin was switched to PostgreSQL.</summary>
    Succeeded,

    /// <summary>The migration failed; SQLite is still active and untouched.</summary>
    Failed,
}
