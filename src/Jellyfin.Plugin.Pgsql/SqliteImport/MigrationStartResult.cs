using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// The answer to a request to start the migration.
/// </summary>
/// <param name="Started">Whether the migration was started in the background.</param>
/// <param name="Message">What happened, or why nothing was started.</param>
public sealed record MigrationStartResult(
    [property: JsonPropertyName("started")] bool Started,
    [property: JsonPropertyName("message")] string Message);
