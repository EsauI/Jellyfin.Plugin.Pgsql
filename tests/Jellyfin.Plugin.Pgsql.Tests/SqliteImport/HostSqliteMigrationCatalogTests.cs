using System;
using Jellyfin.Plugin.Pgsql.Database;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using Jellyfin.Server.Migrations;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

public class HostSqliteMigrationCatalogTests
{
    [Fact]
    public void ReadsTheMigrationIdsFromTheGivenProviderAssembly()
    {
        // This plugin's own assembly stands in for the host's SQLite provider: it has [Migration] types too.
        var catalog = new HostSqliteMigrationCatalog(() => typeof(PostgreSqlDatabaseProvider).Assembly, () => null);

        var ids = catalog.GetSqliteEfMigrationIds();

        Assert.NotNull(ids);
        Assert.Contains("20261019201432_InitialCreate", ids);
        Assert.Single(ids);
    }

    [Fact]
    public void ReadsTheCodeMigrationIdsAsJellyfinBuildsThem()
    {
        var catalog = new HostSqliteMigrationCatalog(() => null, () => typeof(HostSqliteMigrationCatalogTests).Assembly);

        var ids = catalog.GetCodeMigrationIds();

        Assert.NotNull(ids);
        Assert.Equal(["20260915104305_FixNullEncoderPreset"], ids);
    }

    [Fact]
    public void ReportsUnavailable_WhenTheAssembliesCannotBeFound()
    {
        var catalog = new HostSqliteMigrationCatalog(() => null, () => null);

        Assert.Null(catalog.GetSqliteEfMigrationIds());
        Assert.Null(catalog.GetCodeMigrationIds());
    }

    [Fact]
    public void TheDefaultCatalog_DoesNotThrowWhereNoSqliteProviderIsLoaded()
    {
        var ids = new HostSqliteMigrationCatalog().GetSqliteEfMigrationIds();

        Assert.True(ids is null || ids.Count > 0, "A found provider has migrations.");
        Assert.Throws<ArgumentNullException>(() => new HostSqliteMigrationCatalog(null!, () => null));
        Assert.Throws<ArgumentNullException>(() => new HostSqliteMigrationCatalog(() => null, null!));
    }

    [JellyfinMigration("2026-09-15T10:43:05", "FixNullEncoderPreset")]
    private static class MarkedCodeMigration;
}
