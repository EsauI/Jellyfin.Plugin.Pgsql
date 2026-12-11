using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// What the page shows about the migration run.
/// </summary>
public sealed class MigrationStatus
{
    /// <summary>Gets or sets the state of the run.</summary>
    [JsonPropertyName("state")]
    public MigrationState State { get; set; }

    /// <summary>Gets or sets the table being copied.</summary>
    [JsonPropertyName("currentTable")]
    public string? CurrentTable { get; set; }

    /// <summary>Gets or sets the number of tables already copied.</summary>
    [JsonPropertyName("tablesDone")]
    public int TablesDone { get; set; }

    /// <summary>Gets or sets the number of tables to copy.</summary>
    [JsonPropertyName("tablesTotal")]
    public int TablesTotal { get; set; }

    /// <summary>Gets or sets the rows copied so far in the current table.</summary>
    [JsonPropertyName("rowsCopied")]
    public long RowsCopied { get; set; }

    /// <summary>Gets or sets the verified per-table result of a successful run.</summary>
    [JsonPropertyName("tables")]
    public IReadOnlyList<TableCopyResult> Tables { get; set; } = [];

    /// <summary>Gets or sets what happened, in plain language.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>Gets or sets why the run failed.</summary>
    [JsonPropertyName("error")]
    public string? Error { get; set; }

    /// <summary>Gets or sets when the run started (UTC).</summary>
    [JsonPropertyName("startedUtc")]
    public DateTime? StartedUtc { get; set; }

    /// <summary>Gets or sets when the run ended (UTC).</summary>
    [JsonPropertyName("finishedUtc")]
    public DateTime? FinishedUtc { get; set; }
}
