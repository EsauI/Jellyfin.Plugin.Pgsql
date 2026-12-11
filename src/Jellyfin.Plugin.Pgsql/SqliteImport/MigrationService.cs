using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Pgsql.Setup;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Runs one background migration; only a verified run switches Jellyfin to PostgreSQL and restarts it.
/// </summary>
/// <param name="setup">The guided setup service, which resolves the connection settings.</param>
/// <param name="migrator">The migrator.</param>
/// <param name="store">The <c>database.xml</c> store.</param>
/// <param name="guard">The guard shared with the other actions that change the database.</param>
/// <param name="systemManager">The system manager used to restart the server.</param>
/// <param name="logger">The logger.</param>
public sealed partial class MigrationService(
    GuidedSetupService setup,
    ISqliteToPostgreSqlMigrator migrator,
    IDatabaseConfigurationStore store,
    DatabaseSwitchGuard guard,
    ISystemManager systemManager,
    ILogger<MigrationService> logger)
{
    private const string MigrationActivity = "a migration from SQLite to PostgreSQL is running";

    private const string NothingSwitched = "The migration failed. Nothing was switched: Jellyfin still uses SQLite and jellyfin.db is untouched.";

    private const string CopiedButNotSwitched =
        "The data was copied into PostgreSQL and verified, but Jellyfin could not be switched to it: Jellyfin still uses SQLite and jellyfin.db is untouched. The PostgreSQL database is no longer empty, so to migrate again use a new, empty database (or empty this one).";

    private readonly object _gate = new();
    private MigrationStatus _status = new() { State = MigrationState.Idle };

    /// <summary>
    /// Gets the task of the run in progress or the last run, for tests.
    /// </summary>
    internal Task? Completion { get; private set; }

    /// <summary>
    /// Validates the settings and the SQLite database and starts the migration in the background.
    /// </summary>
    /// <param name="settings">The submitted PostgreSQL settings.</param>
    /// <param name="cancellationToken">The cancellation token of the request (not of the run).</param>
    /// <returns>Whether the run started.</returns>
    public async Task<MigrationStartResult> StartAsync(ConnectionSettings settings, CancellationToken cancellationToken)
    {
        var (connectionString, blocker) = setup.ResolveConnectionString(settings);
        if (connectionString is null)
        {
            return Refused(blocker!);
        }

        if (GetStatus().State == MigrationState.Succeeded)
        {
            return Refused("The data was already migrated; Jellyfin is restarting to use PostgreSQL.");
        }

        if (!guard.TryClaim(MigrationActivity, out var busyWith))
        {
            return new MigrationStartResult(false, "Nothing was changed: " + busyWith + ".");
        }

        MigrationStatus previous;
        lock (_gate)
        {
            previous = _status;
            _status = new MigrationStatus { State = MigrationState.Running, StartedUtc = DateTime.UtcNow };
        }

        try
        {
            var preflight = await migrator.CheckAsync(connectionString, cancellationToken).ConfigureAwait(false);
            if (!preflight.CanMigrate)
            {
                Abandon(previous);
                return Refused(string.Join(" ", preflight.Problems));
            }
        }
        catch
        {
            Abandon(previous);
            throw;
        }

        Completion = Task.Run(() => RunAsync(connectionString), CancellationToken.None);
        return new MigrationStartResult(true, "The migration started. Jellyfin keeps running on SQLite until it finishes and is verified.");
    }

    /// <summary>
    /// Gets the state of the run.
    /// </summary>
    /// <returns>A snapshot of the status.</returns>
    public MigrationStatus GetStatus() => Volatile.Read(ref _status);

    private static MigrationStartResult Refused(string reason) => new(false, "Nothing was changed. " + reason);

    private static MigrationStatus Copy(MigrationStatus status) => new()
    {
        State = status.State,
        CurrentTable = status.CurrentTable,
        TablesDone = status.TablesDone,
        TablesTotal = status.TablesTotal,
        RowsCopied = status.RowsCopied,
        Tables = status.Tables,
        Message = status.Message,
        Error = status.Error,
        StartedUtc = status.StartedUtc,
        FinishedUtc = status.FinishedUtc,
    };

    private void Abandon(MigrationStatus previous)
    {
        lock (_gate)
        {
            _status = previous;
        }

        guard.Release();
    }

    private void Update(Func<MigrationStatus, MigrationStatus> change)
    {
        lock (_gate)
        {
            _status = change(_status);
        }
    }

    private async Task RunAsync(string connectionString)
    {
        LogStarted();
        MigrationReport report;
        try
        {
            var progress = new StatusProgress(value => Update(status =>
            {
                var next = Copy(status);
                next.CurrentTable = value.Table;
                next.TablesDone = value.TablesDone;
                next.TablesTotal = value.TablesTotal;
                next.RowsCopied = value.RowsCopied;
                return next;
            }));
            report = await migrator.MigrateAsync(connectionString, progress, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A failed background run must be reported on the page, never crash the server.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(ex);
            Fail(NothingSwitched, ex.Message);
            return;
        }

        try
        {
            store.SavePostgreSql(connectionString);
        }
#pragma warning disable CA1031 // See above.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSwitchFailed(ex);
            Fail(CopiedButNotSwitched, ex.Message);
            return;
        }

        await RefreshStatisticsAsync(connectionString).ConfigureAwait(false);

        var rows = report.Tables.Sum(table => table.TargetRows);
        Update(status =>
        {
            var next = Copy(status);
            next.State = MigrationState.Succeeded;
            next.Tables = report.Tables;
            next.TablesDone = report.Tables.Count;
            next.TablesTotal = report.Tables.Count;
            next.FinishedUtc = DateTime.UtcNow;
            next.Message = string.Create(
                CultureInfo.InvariantCulture,
                $"Migrated {report.Tables.Count} tables ({rows} rows) in {report.Duration.TotalSeconds:F0} s and verified every table. Jellyfin is restarting to use PostgreSQL; jellyfin.db was left untouched.");
            return next;
        });
        LogSucceeded();

        // The guard stays claimed: the restart replaces this process.
        systemManager.Restart();
    }

    private async Task RefreshStatisticsAsync(string connectionString)
    {
        // The data is committed and verified; statistics only speed up the first queries, so a failure does not stop the switch.
        try
        {
            await migrator.RefreshStatisticsAsync(connectionString, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // See above.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStatisticsFailed(ex);
        }
    }

    private void Fail(string message, string error)
    {
        Update(status =>
        {
            var next = Copy(status);
            next.State = MigrationState.Failed;
            next.Error = error;
            next.Message = message;
            next.FinishedUtc = DateTime.UtcNow;
            return next;
        });
        guard.Release();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Migration from SQLite to PostgreSQL started")]
    private partial void LogStarted();

    [LoggerMessage(Level = LogLevel.Information, Message = "Migration from SQLite to PostgreSQL succeeded; restarting Jellyfin")]
    private partial void LogSucceeded();

    [LoggerMessage(Level = LogLevel.Error, Message = "Migration from SQLite to PostgreSQL failed; SQLite stays active")]
    private partial void LogFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The data was copied into PostgreSQL but database.xml could not be updated; SQLite stays active")]
    private partial void LogSwitchFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ANALYZE after the migration failed; PostgreSQL will gather statistics on its own")]
    private partial void LogStatisticsFailed(Exception exception);

    private sealed class StatusProgress(Action<MigrationProgress> apply) : IProgress<MigrationProgress>
    {
        public void Report(MigrationProgress value) => apply(value);
    }
}
