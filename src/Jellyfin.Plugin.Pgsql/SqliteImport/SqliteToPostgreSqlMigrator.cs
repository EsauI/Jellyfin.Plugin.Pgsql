using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Pgsql.Database;
using Jellyfin.Plugin.Pgsql.Setup;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Copies Jellyfin's SQLite database into PostgreSQL.
/// </summary>
/// <remarks>
/// Only reads the live <c>jellyfin.db</c>: it copies a consistent snapshot. Schema and data are written to PostgreSQL in one
/// transaction, so any failure leaves the target empty and the migration can be repeated.
/// </remarks>
/// <param name="store">The <c>database.xml</c> store.</param>
/// <param name="checker">The PostgreSQL connection checker.</param>
/// <param name="applicationPaths">The application paths.</param>
/// <param name="catalog">The SQLite EF migration catalog.</param>
/// <param name="logger">The logger.</param>
public sealed partial class SqliteToPostgreSqlMigrator(
    IDatabaseConfigurationStore store,
    IConnectionChecker checker,
    IApplicationPaths applicationPaths,
    ISqliteMigrationCatalog catalog,
    ILogger<SqliteToPostgreSqlMigrator> logger) : ISqliteToPostgreSqlMigrator
{
    private const string SqliteDatabaseType = "Jellyfin-SQLite";
    private const string WorkFolderName = "pgsql-migration";
    private const int ProgressInterval = 5000;

    private const string CatalogUnavailable =
        "The migrations of this Jellyfin could not be inspected, so its schema and code migrations cannot be told apart. Nothing was changed.";

    /// <inheritdoc />
    public async Task<MigrationPreflight> CheckAsync(string connectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var problems = new List<string>();
        string? version = null;

        if (string.Equals(store.Read().DatabaseType, SqliteDatabaseType, StringComparison.OrdinalIgnoreCase))
        {
            var problem = InspectSqlite(store.SqliteDatabasePath, out version);
            if (problem is not null)
            {
                problems.Add(problem);
            }
        }
        else
        {
            problems.Add("Jellyfin is not using SQLite, so there is nothing to migrate from.");
        }

        problems.AddRange(await InspectTargetAsync(connectionString, cancellationToken).ConfigureAwait(false));
        return new MigrationPreflight(problems.Count == 0, problems, version, SqliteSchemaGate.SupportedMigrationId);
    }

    /// <inheritdoc />
    public async Task<MigrationReport> MigrateAsync(string connectionString, IProgress<MigrationProgress>? progress, CancellationToken cancellationToken)
    {
        var preflight = await CheckAsync(connectionString, cancellationToken).ConfigureAwait(false);
        if (!preflight.CanMigrate)
        {
            throw new InvalidOperationException(string.Join(" ", preflight.Problems));
        }

        var clock = Stopwatch.StartNew();
        var workFolder = Path.Combine(applicationPaths.CachePath, WorkFolderName);
        var sqlitePath = store.SqliteDatabasePath;
        LogSnapshotting(sqlitePath);
        using var snapshot = SqliteSnapshot.Take(sqlitePath, workFolder);

        IReadOnlyList<TableCopyResult> tables;
        var source = SqliteSnapshot.Open(snapshot.Path, SqliteOpenMode.ReadOnly);
        await using (source.ConfigureAwait(false))
        {
            // The live file may have changed since the check; the snapshot is what gets copied.
            var history = SqliteDatabaseReader.ReadHistory(source);
            var (efIds, codeIds) = ReadCatalog() ?? throw new InvalidOperationException(CatalogUnavailable);
            if (SqliteSchemaGate.Evaluate(history.Select(row => row.Id), efIds, codeIds, out _) is { } mismatch)
            {
                throw new InvalidOperationException(mismatch);
            }

            ThrowOnOrphans(SqliteOrphanFinder.Find(source));
            tables = await CopyAsync(source, connectionString, history.Where(row => codeIds.Contains(row.Id)).ToList(), progress, cancellationToken).ConfigureAwait(false);
        }

        var rows = tables.Sum(table => table.TargetRows);
        var elapsed = clock.Elapsed;
        LogMigrated(tables.Count, rows, elapsed.TotalSeconds);
        return new MigrationReport(tables, elapsed);
    }

    /// <inheritdoc />
    public async Task RefreshStatisticsAsync(string connectionString, CancellationToken cancellationToken)
    {
        var builder = SessionSettings.Parse(connectionString);
        builder.Pooling = false;
        builder.CommandTimeout = 0;
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "ANALYZE";
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void ThrowOnOrphans(IReadOnlyList<OrphanReference> orphans)
    {
        if (orphans.Count == 0)
        {
            return;
        }

        var message = new StringBuilder("The SQLite database contains rows that reference rows that do not exist, which PostgreSQL does not accept. Nothing was changed; the plugin never drops or repairs data silently.");
        foreach (var orphan in orphans)
        {
            message.Append(CultureInfo.InvariantCulture, $"{Environment.NewLine}- {orphan.Table}: {orphan.Count} row(s) with ({string.Join(", ", orphan.Columns)}) pointing to missing rows of {orphan.Parent}");
            if (orphan.SampleRowIds.Count > 0)
            {
                message.Append(CultureInfo.InvariantCulture, $" (SQLite rowid {string.Join(", ", orphan.SampleRowIds)}{(orphan.Count > orphan.SampleRowIds.Count ? ", ..." : string.Empty)})");
            }
        }

        throw new InvalidOperationException(message.ToString());
    }

    private static void ThrowOnMismatch(IReadOnlyDictionary<string, IReadOnlyList<PostgreSqlColumn>> target, IReadOnlyList<string> sourceTables)
    {
        var missing = target.Keys.Except(sourceTables, StringComparer.OrdinalIgnoreCase).ToList();
        var extra = sourceTables.Except(target.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0 && extra.Count == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            "The SQLite tables do not match the PostgreSQL schema of this plugin"
            + (missing.Count > 0 ? $"; missing in SQLite: {string.Join(", ", missing)}" : string.Empty)
            + (extra.Count > 0 ? $"; not in PostgreSQL: {string.Join(", ", extra)}" : string.Empty)
            + ". Nothing was changed.");
    }

    private static List<(PostgreSqlColumn Column, string Source)> MatchColumns(string table, IReadOnlyList<PostgreSqlColumn> target, IReadOnlyList<string> source)
    {
        var sourceByName = source.ToDictionary(name => name, StringComparer.OrdinalIgnoreCase);
        var unmatched = target.Where(column => !sourceByName.ContainsKey(column.Name)).Select(column => column.Name).ToList();
        var surplus = source.Where(name => target.All(column => !string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unmatched.Count > 0 || surplus.Count > 0)
        {
            throw new InvalidOperationException(
                $"The columns of '{table}' differ between SQLite and PostgreSQL (missing in SQLite: {string.Join(", ", unmatched)}; not in PostgreSQL: {string.Join(", ", surplus)}). Nothing was changed.");
        }

        var unsupported = target.FirstOrDefault(column => !SqliteValueWriter.Supports(column.TypeName));
        if (unsupported is not null)
        {
            throw new NotSupportedException($"The column '{table}.{unsupported.Name}' has the type '{unsupported.TypeName}', which the SQLite import cannot fill. Nothing was changed.");
        }

        return [.. target.Select(column => (column, sourceByName[column.Name]))];
    }

    private static async Task<long> CopyTableAsync(
        PostgreSqlImportTarget target,
        SqliteConnection source,
        string table,
        string sourceTable,
        List<(PostgreSqlColumn Column, string Source)> columns,
        int tablesDone,
        int tablesTotal,
        IProgress<MigrationProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var select = source.CreateCommand();
#pragma warning disable CA2100 // Identifiers come from the PostgreSQL catalog and the SQLite schema, and are quoted.
        select.CommandText = $"SELECT rowid, {string.Join(", ", columns.Select(column => SqliteDatabaseReader.Quote(column.Source)))} FROM {SqliteDatabaseReader.Quote(sourceTable)}";
#pragma warning restore CA2100

        var importer = await target.BeginCopyAsync(table, columns.Select(column => column.Column.Name), cancellationToken).ConfigureAwait(false);
        await using (importer.ConfigureAwait(false))
        {
            long rows = 0;
            var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    await importer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                    for (var i = 0; i < columns.Count; i++)
                    {
                        var raw = await reader.IsDBNullAsync(i + 1, cancellationToken).ConfigureAwait(false) ? null : reader.GetValue(i + 1);
                        try
                        {
                            await SqliteValueWriter.WriteAsync(importer, columns[i].Column.TypeName, raw, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is FormatException or OverflowException or JsonException or InvalidCastException)
                        {
                            throw new InvalidOperationException(
                                $"Cannot copy {table}.{columns[i].Column.Name} (SQLite rowid {reader.GetInt64(0).ToString(CultureInfo.InvariantCulture)}) to {columns[i].Column.TypeName}: {ex.Message} Nothing was changed.",
                                ex);
                        }
                    }

                    if (++rows % ProgressInterval == 0)
                    {
                        progress?.Report(new MigrationProgress(table, tablesDone, tablesTotal, rows));
                    }
                }
            }

            return (long)await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task VerifyAsync(PostgreSqlImportTarget target, IReadOnlyList<TableCopyResult> results, CancellationToken cancellationToken)
    {
        var mismatches = new List<string>();
        foreach (var result in results)
        {
            var actual = await target.CountRowsAsync(result.Table, cancellationToken).ConfigureAwait(false);
            if (actual != result.SourceRows)
            {
                mismatches.Add($"{result.Table} (SQLite {result.SourceRows}, PostgreSQL {actual})");
            }
        }

        if (mismatches.Count > 0)
        {
            throw new InvalidOperationException($"The row counts differ after the copy: {string.Join(", ", mismatches)}. Nothing was changed.");
        }
    }

    private static async Task<IReadOnlyList<TableCopyResult>> CopyAsync(
        SqliteConnection source,
        string connectionString,
        IReadOnlyList<(string Id, string ProductVersion)> codeMigrations,
        IProgress<MigrationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var target = await PostgreSqlImportTarget.BeginAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using (target.ConfigureAwait(false))
        {
            await target.CreateSchemaAsync(cancellationToken).ConfigureAwait(false);
            var schema = await target.ReadColumnsAsync(cancellationToken).ConfigureAwait(false);
            var sourceTables = SqliteDatabaseReader.ListDataTables(source);
            ThrowOnMismatch(schema, sourceTables);

            await target.RemoveSeedRowsAsync(schema.Keys, cancellationToken).ConfigureAwait(false);
            await target.DeferForeignKeysAsync(cancellationToken).ConfigureAwait(false);

            var results = new List<TableCopyResult>();
            var done = 0;
            foreach (var (table, columns) in schema)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourceTable = sourceTables.First(name => string.Equals(name, table, StringComparison.OrdinalIgnoreCase));
                var matched = MatchColumns(table, columns, SqliteDatabaseReader.ListColumns(source, sourceTable));
                var expected = SqliteDatabaseReader.CountRows(source, sourceTable);
                var copied = await CopyTableAsync(target, source, table, sourceTable, matched, done, schema.Count, progress, cancellationToken).ConfigureAwait(false);
                if (copied != expected)
                {
                    throw new InvalidOperationException($"'{table}': {expected} row(s) in SQLite but {copied} were copied. Nothing was changed.");
                }

                results.Add(new TableCopyResult(table, expected, copied));
                progress?.Report(new MigrationProgress(table, ++done, schema.Count, copied));
            }

            await target.InsertHistoryAsync(codeMigrations, cancellationToken).ConfigureAwait(false);
            await target.RestoreForeignKeysAsync(cancellationToken).ConfigureAwait(false);
            await target.ResynchronizeSequencesAsync(cancellationToken).ConfigureAwait(false);
            await VerifyAsync(target, results, cancellationToken).ConfigureAwait(false);

            await target.CommitAsync(cancellationToken).ConfigureAwait(false);
            return results;
        }
    }

    private (IReadOnlySet<string> EfIds, IReadOnlySet<string> CodeIds)? ReadCatalog()
        => (catalog.GetSqliteEfMigrationIds(), catalog.GetCodeMigrationIds()) is ({ } efIds, { } codeIds) ? (efIds, codeIds) : null;

    private string? InspectSqlite(string path, out string? version)
    {
        version = null;
        if (!File.Exists(path))
        {
            return $"jellyfin.db was not found at {path}.";
        }

        if (ReadCatalog() is not (var efIds, var codeIds))
        {
            return CatalogUnavailable;
        }

        try
        {
            using var connection = SqliteSnapshot.Open(path, SqliteOpenMode.ReadOnly);
            return SqliteSchemaGate.Evaluate(SqliteDatabaseReader.ReadHistory(connection).Select(row => row.Id), efIds, codeIds, out version);
        }
        catch (SqliteException ex)
        {
            LogSqliteUnreadable(ex);
            return $"jellyfin.db could not be read ({ex.Message}); it is not a Jellyfin database or it is locked.";
        }
    }

    private async Task<IEnumerable<string>> InspectTargetAsync(string connectionString, CancellationToken cancellationToken)
    {
        var assessment = await checker.CheckAsync(connectionString, cancellationToken).ConfigureAwait(false);
        if (!assessment.Connected)
        {
            return assessment.Blockers;
        }

        var problems = new List<string>();
        if (!assessment.CanCreateDatabase)
        {
            problems.Add("The PostgreSQL role needs the CREATEDB privilege: the plugin clones the database to back it up. Run ALTER ROLE <role> CREATEDB.");
        }

        if (!assessment.OwnsDatabase)
        {
            problems.Add("The PostgreSQL role must own the database (or be a superuser): backups and restores clone it. Run ALTER DATABASE <database> OWNER TO <role>.");
        }

        if (assessment.TargetState != TargetState.Empty)
        {
            problems.Add("The PostgreSQL database must be empty to receive the migration; it already contains tables. Use a new, empty database.");
        }

        return problems;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Taking a consistent snapshot of {Path} for the migration to PostgreSQL")]
    private partial void LogSnapshotting(string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Migrated {Tables} table(s) and {Rows} row(s) from SQLite to PostgreSQL in {Seconds:F1} s")]
    private partial void LogMigrated(int tables, long rows, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "jellyfin.db could not be read for the migration check")]
    private partial void LogSqliteUnreadable(Exception exception);
}
