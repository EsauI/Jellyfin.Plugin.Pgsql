using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Plugin.Pgsql.Setup;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using MediaBrowser.Controller;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

public class MigrationServiceTests
{
    private static readonly ConnectionSettings Settings = new() { Host = "db", Database = "jf", Username = "jf", Password = "pw" };

    private readonly IDatabaseConfigurationStore _store = Substitute.For<IDatabaseConfigurationStore>();
    private readonly ISqliteToPostgreSqlMigrator _migrator = Substitute.For<ISqliteToPostgreSqlMigrator>();
    private readonly ISystemManager _systemManager = Substitute.For<ISystemManager>();
    private readonly IConnectionChecker _checker = Substitute.For<IConnectionChecker>();
    private readonly DatabaseSwitchGuard _guard = new();

    public MigrationServiceTests()
    {
        _store.Read().Returns(new DatabaseConfigurationOptions { DatabaseType = "Jellyfin-SQLite" });
        _migrator.CheckAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new MigrationPreflight(true, [], SqliteSchemaGate.SupportedMigrationId, SqliteSchemaGate.SupportedMigrationId));
    }

    [Fact]
    public void Status_IsIdleBeforeAnyRun()
    {
        var status = Service().GetStatus();

        Assert.Equal(MigrationState.Idle, status.State);
        Assert.Empty(status.Tables);
    }

    [Fact]
    public async Task Start_WhenItSucceeds_SwitchesTheServerToPostgreSqlAndRestartsOnce()
    {
        var report = new MigrationReport([new TableCopyResult("BaseItems", 5, 5), new TableCopyResult("Users", 1, 1)], TimeSpan.FromSeconds(3));
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>()).Returns(report);
        var service = Service();

        var started = await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        Assert.True(started.Started);
        var status = service.GetStatus();
        Assert.Equal(MigrationState.Succeeded, status.State);
        Assert.Equal(report.Tables, status.Tables);
        Assert.Null(status.Error);
        _store.Received(1).SavePostgreSql(Arg.Is<string>(cs => cs.Contains("Host=db", StringComparison.Ordinal) && cs.Contains("Password=pw", StringComparison.Ordinal)));
        _systemManager.Received(1).Restart();
    }

    [Fact]
    public async Task Start_WhenTheMigrationFails_SwitchesNothingAndKeepsSqlite()
    {
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns<Task<MigrationReport>>(_ => throw new InvalidOperationException("Row counts differ in Users."));
        var service = Service();

        await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        var status = service.GetStatus();
        Assert.Equal(MigrationState.Failed, status.State);
        Assert.Contains("Row counts differ in Users.", status.Error, StringComparison.Ordinal);
        _store.DidNotReceiveWithAnyArgs().SavePostgreSql(default!);
        _store.DidNotReceive().SaveSqlite();
        _systemManager.DidNotReceive().Restart();
    }

    [Fact]
    public async Task Start_WhenSavingTheSwitchFails_SaysTheDataIsInPostgreSqlSqliteStaysActiveAndARetryNeedsAnEmptyDatabase()
    {
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new MigrationReport([new TableCopyResult("Users", 1, 1)], TimeSpan.Zero));
        _store.When(store => store.SavePostgreSql(Arg.Any<string>())).Do(_ => throw new InvalidOperationException("disk full"));
        var service = Service();

        await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        var status = service.GetStatus();
        Assert.Equal(MigrationState.Failed, status.State);
        Assert.Equal("disk full", status.Error);
        Assert.Contains("copied into PostgreSQL", status.Message, StringComparison.Ordinal);
        Assert.Contains("Jellyfin still uses SQLite", status.Message, StringComparison.Ordinal);
        Assert.Contains("empty database", status.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was switched", status.Message, StringComparison.Ordinal);
        _store.DidNotReceive().SaveSqlite();
        _systemManager.DidNotReceive().Restart();
    }

    [Fact]
    public async Task Start_WhenRefreshingStatisticsFailsAfterTheVerifiedCopy_StillSwitchesAndRestarts()
    {
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new MigrationReport([new TableCopyResult("Users", 1, 1)], TimeSpan.Zero));
        _migrator.RefreshStatisticsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("ANALYZE was cancelled"));
        var service = Service();

        await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        var status = service.GetStatus();
        Assert.Equal(MigrationState.Succeeded, status.State);
        Assert.Null(status.Error);
        _store.Received(1).SavePostgreSql(Arg.Any<string>());
        _systemManager.Received(1).Restart();
    }

    [Fact]
    public async Task ApplyAndSwitchBack_WhileAMigrationRuns_AreRefusedAndWriteNothing()
    {
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = BlockTheRun(running);
        var setup = Setup();
        var service = Service(setup);
        await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await running.Task.WaitAsync(TestContext.Current.CancellationToken);

        var apply = await setup.ApplyAsync(Settings, TestContext.Current.CancellationToken);
        var switchBack = setup.SwitchToSqlite();

        Assert.False(apply.Succeeded);
        Assert.Equal("Nothing was changed: a migration from SQLite to PostgreSQL is running.", apply.Message);
        Assert.False(switchBack.Succeeded);
        Assert.Equal("Nothing was changed: a migration from SQLite to PostgreSQL is running.", switchBack.Message);
        await _checker.DidNotReceiveWithAnyArgs().CheckAsync(default!, Arg.Any<CancellationToken>());
        _store.DidNotReceiveWithAnyArgs().SavePostgreSql(default!);
        _store.DidNotReceive().SaveSqlite();

        release.SetResult(new MigrationReport([], TimeSpan.Zero));
        await service.Completion!;
    }

    [Fact]
    public async Task Start_WhileApplyIsInProgress_IsRefused_AndIsAcceptedOnceApplyGaveUp()
    {
        var assessment = new TaskCompletionSource<ConnectionAssessment>(TaskCreationOptions.RunContinuationsAsynchronously);
        _checker.CheckAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(assessment.Task);
        var setup = Setup();
        var service = Service(setup);
        var apply = setup.ApplyAsync(Settings, TestContext.Current.CancellationToken);

        var duringApply = await service.StartAsync(Settings, TestContext.Current.CancellationToken);

        Assert.False(duringApply.Started);
        Assert.Equal("Nothing was changed: Jellyfin is being switched to PostgreSQL.", duringApply.Message);
        Assert.Equal(MigrationState.Idle, service.GetStatus().State);
        await _migrator.DidNotReceiveWithAnyArgs().CheckAsync(default!, Arg.Any<CancellationToken>());

        assessment.SetResult(new ConnectionAssessment { Blockers = ["Could not reach PostgreSQL at db:5432."] });
        Assert.False((await apply).Succeeded);
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new MigrationReport([], TimeSpan.Zero));
        var afterApply = await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        Assert.True(afterApply.Started);
    }

    [Fact]
    public async Task Start_WhileSwitchingBackIsInProgress_IsRefused()
    {
        _store.Read().Returns(new DatabaseConfigurationOptions { DatabaseType = "PLUGIN_PROVIDER" });
        _store.SqliteDatabaseExists.Returns(true);
        var setup = Setup();
        var service = Service(setup);
        Task<MigrationStartResult>? duringSwitchBack = null;
        _store.When(store => store.SaveSqlite()).Do(_ => duringSwitchBack = service.StartAsync(Settings, TestContext.Current.CancellationToken));

        Assert.True(setup.SwitchToSqlite().Succeeded);

        var refused = await duringSwitchBack!;
        Assert.False(refused.Started);
        Assert.Equal("Nothing was changed: Jellyfin is being switched back to SQLite.", refused.Message);
        await _migrator.DidNotReceiveWithAnyArgs().CheckAsync(default!, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Start_RefusesASecondRunWhileOneIsRunning()
    {
        var release = new TaskCompletionSource<MigrationReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                running.SetResult();
                return release.Task;
            });
        var service = Service();

        var first = await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await running.Task.WaitAsync(TestContext.Current.CancellationToken);
        var second = await service.StartAsync(Settings, TestContext.Current.CancellationToken);

        Assert.True(first.Started);
        Assert.False(second.Started);
        Assert.Equal("Nothing was changed: a migration from SQLite to PostgreSQL is running.", second.Message);
        Assert.Equal(MigrationState.Running, service.GetStatus().State);
        await _migrator.Received(1).MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>());

        release.SetResult(new MigrationReport([], TimeSpan.Zero));
        await service.Completion!;
    }

    [Fact]
    public async Task Start_AfterAFailedRun_AllowsARetry()
    {
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns<Task<MigrationReport>>(_ => throw new InvalidOperationException("boom"));
        var service = Service();
        await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        var retry = await service.StartAsync(Settings, TestContext.Current.CancellationToken);
        await service.Completion!;

        Assert.True(retry.Started);
    }

    [Fact]
    public async Task Start_WhenTheChecksFail_StartsNothing()
    {
        _migrator.CheckAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new MigrationPreflight(false, ["The database is at schema X."], "X", SqliteSchemaGate.SupportedMigrationId));
        var service = Service();

        var started = await service.StartAsync(Settings, TestContext.Current.CancellationToken);

        Assert.False(started.Started);
        Assert.Contains("The database is at schema X.", started.Message, StringComparison.Ordinal);
        Assert.Equal(MigrationState.Idle, service.GetStatus().State);
        await _migrator.DidNotReceiveWithAnyArgs().MigrateAsync(default!, default, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Start_WithInvalidSettings_StartsNothing()
    {
        var service = Service();

        var started = await service.StartAsync(new ConnectionSettings { Host = string.Empty, Username = "jf" }, TestContext.Current.CancellationToken);

        Assert.False(started.Started);
        await _migrator.DidNotReceiveWithAnyArgs().CheckAsync(default!, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Status_FollowsTheProgressOfTheRun()
    {
        var release = new TaskCompletionSource<MigrationReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reporter = new TaskCompletionSource<IProgress<MigrationProgress>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                reporter.SetResult(call.ArgAt<IProgress<MigrationProgress>>(1));
                return release.Task;
            });
        var service = Service();
        await service.StartAsync(Settings, TestContext.Current.CancellationToken);

        (await reporter.Task.WaitAsync(TestContext.Current.CancellationToken)).Report(new MigrationProgress("UserData", 4, 33, 1200));

        var status = service.GetStatus();
        Assert.Equal("UserData", status.CurrentTable);
        Assert.Equal(4, status.TablesDone);
        Assert.Equal(33, status.TablesTotal);
        Assert.Equal(1200, status.RowsCopied);

        release.SetResult(new MigrationReport([], TimeSpan.Zero));
        await service.Completion!;
    }

    private MigrationService Service(GuidedSetupService? setup = null)
        => new(setup ?? Setup(), _migrator, _store, _guard, _systemManager, NullLogger<MigrationService>.Instance);

    private GuidedSetupService Setup()
    {
        var folders = Substitute.For<IPluginFolderInspector>();
        folders.FindProviderFolders().Returns([]);
        return new GuidedSetupService(_store, _checker, folders, _guard);
    }

    private TaskCompletionSource<MigrationReport> BlockTheRun(TaskCompletionSource running)
    {
        var release = new TaskCompletionSource<MigrationReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _migrator.MigrateAsync(Arg.Any<string>(), Arg.Any<IProgress<MigrationProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                running.SetResult();
                return release.Task;
            });
        return release;
    }
}
