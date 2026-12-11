using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using Jellyfin.Plugin.Pgsql.Tests.Database;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

public class SqliteSchemaGateTests
{
    private static readonly HashSet<string> EfIds = [.. FixtureCatalog.EfIds];

    private static readonly HashSet<string> CodeIds = [.. Jellyfin124CodeMigrations.SeededIds, "20300101000000_ALateCodeMigration"];

    [Fact]
    public void Evaluate_AcceptsADatabaseWhoseLastEfMigrationIsTheSupportedOne()
    {
        var problem = SqliteSchemaGate.Evaluate(History(FixtureCatalog.Supported), EfIds, CodeIds, out var last);

        Assert.Null(problem);
        Assert.Equal(FixtureCatalog.Supported, last);
        Assert.Equal("20261002210711_MakeOwnerIdIndexesPartial", SqliteSchemaGate.SupportedMigrationId);
    }

    [Fact]
    public void Evaluate_RefusesAnOlderSchema_NamingBothVersions()
    {
        var problem = SqliteSchemaGate.Evaluate(History("20250101000000_FixtureTwo"), EfIds, CodeIds, out var last);

        Assert.Equal("20250101000000_FixtureTwo", last);
        Assert.NotNull(problem);
        Assert.Contains("20250101000000_FixtureTwo", problem, StringComparison.Ordinal);
        Assert.Contains(SqliteSchemaGate.SupportedMigrationId, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_RefusesANewerSchema_NamingBothVersions()
    {
        var problem = SqliteSchemaGate.Evaluate(History(FixtureCatalog.Supported, FixtureCatalog.FutureMigration), EfIds, CodeIds, out var last);

        Assert.Equal(FixtureCatalog.FutureMigration, last);
        Assert.NotNull(problem);
        Assert.Contains(FixtureCatalog.FutureMigration, problem, StringComparison.Ordinal);
        Assert.Contains(SqliteSchemaGate.SupportedMigrationId, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_IgnoresCodeMigrationsThatSortAfterTheLastEfMigration()
    {
        var problem = SqliteSchemaGate.Evaluate(History(FixtureCatalog.Supported, "20300101000000_ALateCodeMigration"), EfIds, CodeIds, out var last);

        Assert.Null(problem);
        Assert.Equal(FixtureCatalog.Supported, last);
    }

    [Fact]
    public void Evaluate_RefusesAHistoryWithoutAnyEfMigration()
    {
        var problem = SqliteSchemaGate.Evaluate(Jellyfin124CodeMigrations.SeededIds, EfIds, CodeIds, out var last);

        Assert.Null(last);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Evaluate_RefusesAMigrationUnknownToTheRunningJellyfin_EvenAfterTheSupportedOne()
    {
        var hostEfIds = EfIds.Where(id => id != FixtureCatalog.FutureMigration).ToHashSet();

        var problem = SqliteSchemaGate.Evaluate(History(FixtureCatalog.Supported, FixtureCatalog.FutureMigration), hostEfIds, CodeIds, out var last);

        Assert.NotNull(problem);
        Assert.Contains(FixtureCatalog.FutureMigration, problem, StringComparison.Ordinal);
        Assert.Contains(SqliteSchemaGate.SupportedMigrationId, problem, StringComparison.Ordinal);
        Assert.Equal(FixtureCatalog.Supported, last);
    }

    [Fact]
    public void Evaluate_AcceptsAnUnknownIdThatSortsBeforeTheSupportedMigration()
    {
        var problem = SqliteSchemaGate.Evaluate(History(FixtureCatalog.Supported, "20260302090000_MigrateRatingLevels"), EfIds, CodeIds, out var last);

        Assert.Null(problem);
        Assert.Equal(FixtureCatalog.Supported, last);
    }

    [Fact]
    public void Evaluate_RefusesAnUnknownIdThatSortsAfterTheSupportedMigration_NamingIt()
    {
        var problem = SqliteSchemaGate.Evaluate(History(FixtureCatalog.Supported, "20261201000000_FromANewerJellyfin"), EfIds, CodeIds, out _);

        Assert.NotNull(problem);
        Assert.Contains("20261201000000_FromANewerJellyfin", problem, StringComparison.Ordinal);
    }

    private static List<string> History(params string[] efIds)
        => [.. efIds, .. Jellyfin124CodeMigrations.SeededIds];
}
