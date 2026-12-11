using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Pgsql.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// The PostgreSQL side of an import, in one transaction: until <see cref="CommitAsync"/> a failure leaves the database empty.
/// </summary>
internal sealed class PostgreSqlImportTarget : IAsyncDisposable
{
    private const string HistoryTable = "__EFMigrationsHistory";

    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private readonly List<(string Table, string Constraint)> _deferred = [];

    private PostgreSqlImportTarget(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    /// <summary>Opens a connection and begins the transaction.</summary>
    /// <param name="connectionString">The target connection string.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The target.</returns>
    public static async Task<PostgreSqlImportTarget> BeginAsync(string connectionString, CancellationToken cancellationToken)
    {
        // No command timeout: statements over millions of rows are bounded by the cancellation token instead.
        var builder = SessionSettings.Parse(connectionString);
        builder.Pooling = false;
        builder.CommandTimeout = 0;
        builder.Timeout = 15;
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            return new PostgreSqlImportTarget(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Creates the schema with the plugin's migrations and records them in the history.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the schema exists.</returns>
    public async Task CreateSchemaAsync(CancellationToken cancellationToken)
    {
        // Without EF's own transaction statements: this class owns the transaction.
        string script;
        using (var context = new PostgreSqlDesignTimeDbContextFactory().CreateDbContext([]))
        {
            script = context.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.NoTransactions);
        }

        await ExecuteAsync(script, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lists the data tables of the schema with their columns, in column order.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The columns of every table.</returns>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<PostgreSqlColumn>>> ReadColumnsAsync(CancellationToken cancellationToken)
    {
        var tables = new SortedDictionary<string, List<PostgreSqlColumn>>(StringComparer.Ordinal);
        var command = CreateCommand(
            """
            SELECT c.relname, a.attname, a.atttypid::regtype::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid
            WHERE n.nspname = current_schema() AND c.relkind = 'r' AND c.relname <> '__EFMigrationsHistory'
              AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = ''
            ORDER BY c.relname, a.attnum
            """);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!tables.TryGetValue(reader.GetString(0), out var columns))
                    {
                        tables[reader.GetString(0)] = columns = [];
                    }

                    columns.Add(new PostgreSqlColumn(reader.GetString(1), reader.GetString(2)));
                }
            }
        }

        return tables.ToDictionary(table => table.Key, table => (IReadOnlyList<PostgreSqlColumn>)table.Value, StringComparer.Ordinal);
    }

    /// <summary>Removes the rows the migrations seed, so the tables hold exactly what SQLite holds.</summary>
    /// <param name="tables">The data tables of the schema.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the tables are empty.</returns>
    public Task RemoveSeedRowsAsync(IEnumerable<string> tables, CancellationToken cancellationToken)
        => ExecuteAsync($"TRUNCATE {string.Join(", ", tables.Select(TableRef.Quote))}", cancellationToken);

    /// <summary>Defers every foreign key until <see cref="RestoreForeignKeysAsync"/>, so rows can be loaded in any order.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the keys are deferred.</returns>
    public async Task DeferForeignKeysAsync(CancellationToken cancellationToken)
    {
        var command = CreateCommand(
            """
            SELECT cl.relname, con.conname
            FROM pg_constraint con
            JOIN pg_class cl ON cl.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = cl.relnamespace
            WHERE con.contype = 'f' AND n.nspname = current_schema()
            ORDER BY cl.relname, con.conname
            """);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    _deferred.Add((reader.GetString(0), reader.GetString(1)));
                }
            }
        }

        foreach (var (table, constraint) in _deferred)
        {
            await ExecuteAsync($"ALTER TABLE {TableRef.Quote(table)} ALTER CONSTRAINT {TableRef.Quote(constraint)} DEFERRABLE INITIALLY DEFERRED", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Checks every foreign key against the copied data and makes the keys immediate again.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the keys are restored.</returns>
    public async Task RestoreForeignKeysAsync(CancellationToken cancellationToken)
    {
        await ExecuteAsync("SET CONSTRAINTS ALL IMMEDIATE", cancellationToken).ConfigureAwait(false);
        foreach (var (table, constraint) in _deferred)
        {
            await ExecuteAsync($"ALTER TABLE {TableRef.Quote(table)} ALTER CONSTRAINT {TableRef.Quote(constraint)} NOT DEFERRABLE", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Starts a binary COPY into a table.</summary>
    /// <param name="table">The table.</param>
    /// <param name="columns">The columns to fill, in the order the rows are written.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The importer.</returns>
    public async Task<NpgsqlBinaryImporter> BeginCopyAsync(string table, IEnumerable<string> columns, CancellationToken cancellationToken)
        => await _connection.BeginBinaryImportAsync(
            $"COPY {TableRef.Quote(table)} ({string.Join(", ", columns.Select(TableRef.Quote))}) FROM STDIN (FORMAT BINARY)",
            cancellationToken).ConfigureAwait(false);

    /// <summary>Counts the rows of a table.</summary>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The row count.</returns>
    public async Task<long> CountRowsAsync(string table, CancellationToken cancellationToken)
    {
        var command = CreateCommand($"SELECT count(*) FROM {TableRef.Quote(table)}");
        await using (command.ConfigureAwait(false))
        {
            return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
    }

    /// <summary>Records Jellyfin's code migrations, so Jellyfin does not run them again.</summary>
    /// <param name="rows">The migration ids and product versions.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the rows are inserted.</returns>
    public async Task InsertHistoryAsync(IEnumerable<(string Id, string ProductVersion)> rows, CancellationToken cancellationToken)
    {
        foreach (var (id, productVersion) in rows)
        {
            var command = CreateCommand($"INSERT INTO {TableRef.Quote(HistoryTable)} (\"MigrationId\", \"ProductVersion\") VALUES (@id, @version)");
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.AddWithValue("id", id);
                command.Parameters.AddWithValue("version", productVersion);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Moves every identity sequence past the highest copied id.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the sequences are moved.</returns>
    public Task ResynchronizeSequencesAsync(CancellationToken cancellationToken)
        => ExecuteAsync(RestoreCompletionInterceptor.ResynchronizeSql, cancellationToken);

    /// <summary>Commits the schema and the data.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the transaction is committed.</returns>
    public async Task CommitAsync(CancellationToken cancellationToken)
        => await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // Disposing an uncommitted transaction rolls it back.
        await _transaction.DisposeAsync().ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    private NpgsqlCommand CreateCommand(string sql)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
#pragma warning disable CA2100 // Statements are constants or built from quoted catalog names.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command;
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        var command = CreateCommand(sql);
        await using (command.ConfigureAwait(false))
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
