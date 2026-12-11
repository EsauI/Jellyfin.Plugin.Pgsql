using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// A consistent copy of the live SQLite database in a scratch folder; disposing deletes it.
/// </summary>
internal sealed class SqliteSnapshot : IDisposable
{
    private const string FilePrefix = "snapshot-";

    private SqliteSnapshot(string path)
    {
        Path = path;
    }

    /// <summary>Gets the path of the snapshot file.</summary>
    public string Path { get; }

    /// <summary>
    /// Takes a snapshot. Snapshots left behind by a run that died are removed first.
    /// </summary>
    /// <param name="sourcePath">The live database.</param>
    /// <param name="workDirectory">The scratch folder (never the configuration folder).</param>
    /// <returns>The snapshot.</returns>
    public static SqliteSnapshot Take(string sourcePath, string workDirectory)
    {
        Directory.CreateDirectory(workDirectory);
        foreach (var stale in Directory.EnumerateFiles(workDirectory, FilePrefix + "*"))
        {
            File.Delete(stale);
        }

        var snapshot = new SqliteSnapshot(System.IO.Path.Combine(workDirectory, FilePrefix + Guid.NewGuid().ToString("N") + ".db"));
        try
        {
            using var source = Open(sourcePath, SqliteOpenMode.ReadOnly);
            using var destination = Open(snapshot.Path, SqliteOpenMode.ReadWriteCreate);

            // One step runs in a single read transaction, so the copy is point-in-time while Jellyfin keeps writing.
            source.BackupDatabase(destination);
            return snapshot;
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens a SQLite file without pooling, so that closing the connection releases the file.
    /// </summary>
    /// <param name="path">The database file.</param>
    /// <param name="mode">How to open it.</param>
    /// <returns>The open connection.</returns>
    public static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            try
            {
                File.Delete(Path + suffix);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: a leftover is removed by the next run.
            }
        }
    }
}
