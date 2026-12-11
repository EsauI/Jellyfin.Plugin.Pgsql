using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Pgsql.Setup;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

public sealed class MigrationPreflightTests
{
    private const string Target = "Host=db;Database=jf;Username=jf";

    [Fact]
    public async Task Check_AcceptsTheSupportedSchemaAndAnEmptyTarget()
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.True(result.CanMigrate, string.Join(" ", result.Problems));
        Assert.Empty(result.Problems);
        Assert.Equal(FixtureCatalog.Supported, result.SqliteSchemaVersion);
        Assert.Equal(SqliteSchemaGate.SupportedMigrationId, result.SupportedSchemaVersion);
    }

    [Fact]
    public async Task Check_RefusesAnOlderSqliteSchema_NamingBothVersions()
    {
        using var sqlite = SqliteFixture.Create(["20240101000000_FixtureOne", "20250101000000_FixtureTwo"], seed: false);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        var problem = Assert.Single(result.Problems);
        Assert.Contains("20250101000000_FixtureTwo", problem, StringComparison.Ordinal);
        Assert.Contains(FixtureCatalog.Supported, problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_RefusesANewerSqliteSchema_NamingBothVersions()
    {
        using var sqlite = SqliteFixture.Create(FixtureCatalog.EfIds, seed: false);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        var problem = Assert.Single(result.Problems);
        Assert.Contains(FixtureCatalog.FutureMigration, problem, StringComparison.Ordinal);
        Assert.Contains(FixtureCatalog.Supported, problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_RefusesAMigrationTheRunningJellyfinDoesNotKnow_NamingIt()
    {
        using var sqlite = SqliteFixture.Create(FixtureCatalog.EfIds, seed: false);
        var hostWithoutTheFutureMigration = new FixtureCatalog(new HashSet<string>(FixtureCatalog.EfIds.Where(id => id != FixtureCatalog.FutureMigration)));
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()), hostWithoutTheFutureMigration);

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        var problem = Assert.Single(result.Problems);
        Assert.Contains(FixtureCatalog.FutureMigration, problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("20260302090000_MigrateRatingLevels")]
    [InlineData("20250420190000_RemoveDuplicatePlaylistChildren")]
    public async Task Check_AcceptsAnUpgradedHistoryHoldingACodeMigrationThisJellyfinRetired(string retiredId)
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        sqlite.Execute("INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ($id, '12.0.0')", ("$id", retiredId));
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.True(result.CanMigrate, string.Join(" ", result.Problems));
        Assert.Equal(FixtureCatalog.Supported, result.SqliteSchemaVersion);
    }

    [Fact]
    public async Task Check_RefusesWhenJellyfinDoesNotUseSqlite()
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()), databaseType: "PLUGIN_PROVIDER");

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        Assert.Contains(result.Problems, problem => problem.Contains("SQLite", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Check_RefusesWhenTheSqliteFileIsMissing()
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));
        File.Delete(sqlite.Path);

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        Assert.Contains(result.Problems, problem => problem.Contains("not found", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Check_RefusesWhenTheSqliteProviderCannotBeInspected()
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()), new FixtureCatalog(null));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        Assert.Single(result.Problems);
    }

    [Theory]
    [InlineData(TargetState.JellyfinSchema)]
    [InlineData(TargetState.Other)]
    public async Task Check_RefusesATargetThatIsNotEmpty(TargetState state)
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        var assessment = MigratorHarness.UsableEmptyTarget();
        assessment.TargetState = state;
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(assessment));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        Assert.Contains(result.Problems, problem => problem.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Check_RefusesATargetWithoutCreateDbOrOwnership()
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        var assessment = MigratorHarness.UsableEmptyTarget();
        assessment.CanCreateDatabase = false;
        assessment.OwnsDatabase = false;
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(assessment));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        Assert.Contains(result.Problems, problem => problem.Contains("CREATEDB", StringComparison.Ordinal));
        Assert.Contains(result.Problems, problem => problem.Contains("own", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Check_ReportsAnUnreachableTarget()
    {
        using var sqlite = SqliteFixture.Create(seed: false);
        var unreachable = new ConnectionAssessment { Blockers = ["Could not reach PostgreSQL at db:5432."] };
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(unreachable));

        var result = await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.False(result.CanMigrate);
        Assert.Contains("Could not reach PostgreSQL at db:5432.", result.Problems);
    }

    [Fact]
    public async Task Check_ChangesNothing()
    {
        using var sqlite = SqliteFixture.Create();
        var before = SqliteFixture.Hash(sqlite.Path);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        await harness.Migrator.CheckAsync(Target, TestContext.Current.CancellationToken);

        Assert.Equal(before, SqliteFixture.Hash(sqlite.Path));
        Assert.Empty(Directory.GetFileSystemEntries(harness.CacheDirectory));
        Assert.DoesNotContain(harness.Store.ReceivedCalls(), call => call.GetMethodInfo().Name.StartsWith("Save", StringComparison.Ordinal));
    }
}
