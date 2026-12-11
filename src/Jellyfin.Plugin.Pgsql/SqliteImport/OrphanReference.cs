using System.Collections.Generic;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Rows of one table whose foreign key points at a row that does not exist.
/// </summary>
/// <param name="Table">The table holding the rows.</param>
/// <param name="Columns">The foreign key columns.</param>
/// <param name="Parent">The table the key points at.</param>
/// <param name="Count">How many rows are affected.</param>
/// <param name="SampleRowIds">A few SQLite row ids, to find the rows.</param>
internal sealed record OrphanReference(string Table, IReadOnlyList<string> Columns, string Parent, long Count, IReadOnlyList<long> SampleRowIds);
