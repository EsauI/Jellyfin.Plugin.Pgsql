using System;
using System.IO;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Plugin.Pgsql.Setup;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

/// <summary>
/// A migrator wired to a fixture database, a scratch cache directory and a substituted <c>database.xml</c> store.
/// </summary>
internal sealed class MigratorHarness : IDisposable
{
    public MigratorHarness(SqliteFixture sqlite, IConnectionChecker checker, ISqliteMigrationCatalog? catalog = null, string databaseType = "Jellyfin-SQLite")
    {
        Sqlite = sqlite;
        CacheDirectory = Directory.CreateTempSubdirectory("jf-migration-cache-").FullName;

        Store = Substitute.For<IDatabaseConfigurationStore>();
        Store.Read().Returns(new DatabaseConfigurationOptions { DatabaseType = databaseType });
        Store.SqliteDatabasePath.Returns(sqlite.Path);
        Store.SqliteDatabaseExists.Returns(_ => File.Exists(sqlite.Path));

        var paths = Substitute.For<IApplicationPaths>();
        paths.CachePath.Returns(CacheDirectory);
        paths.DataPath.Returns(sqlite.Directory);

        Migrator = new SqliteToPostgreSqlMigrator(Store, checker, paths, catalog ?? FixtureCatalog.Default, NullLogger<SqliteToPostgreSqlMigrator>.Instance);
    }

    public SqliteFixture Sqlite { get; }

    public string CacheDirectory { get; }

    public IDatabaseConfigurationStore Store { get; }

    public SqliteToPostgreSqlMigrator Migrator { get; }

    public static IConnectionChecker CheckerReturning(ConnectionAssessment assessment)
    {
        var checker = Substitute.For<IConnectionChecker>();
        checker.CheckAsync(Arg.Any<string>(), Arg.Any<System.Threading.CancellationToken>()).Returns(assessment);
        return checker;
    }

    public static ConnectionAssessment UsableEmptyTarget() => new()
    {
        Connected = true,
        CanCreateDatabase = true,
        OwnsDatabase = true,
        TargetState = TargetState.Empty,
    };

    public void Dispose() => Directory.Delete(CacheDirectory, recursive: true);
}
