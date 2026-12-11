using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Pgsql.Setup;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using Jellyfin.Plugin.Pgsql.Tests.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

[Trait("Category", "Integration")]
[Collection(PostgreSqlFixtureDefinition.Name)]
public sealed class SqliteMigrationIntegrationTests(PostgreSqlFixture fixture)
{
    private static readonly long[] KeyframeTicks = [0, 100, long.MaxValue];
    private static readonly byte[] Blurhash = [0, 0, 255, 16];

    [Fact]
    public async Task Migrate_CopiesEveryTable_AndEveryRowEqualsItsSourceFieldByField()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var before = SqliteFixture.Hash(sqlite.Path);
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());
        var progress = new RecordingProgress();

        var report = await harness.Migrator.MigrateAsync(target.ConnectionString, progress, token);

        Assert.Equal(sqlite.Tables(), report.Tables.Select(table => table.Table).Order(StringComparer.Ordinal).ToList());
        Assert.All(report.Tables, table =>
        {
            Assert.Equal(SqliteFixture.RowsPerTable, table.SourceRows);
            Assert.Equal(SqliteFixture.RowsPerTable, table.TargetRows);
        });

        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        foreach (var table in sqlite.Tables())
        {
            Assert.Equal(await RowsOf(sqlite.Path, table), await RowsOf(connection, table, token));
        }

        Assert.Equal(before, SqliteFixture.Hash(sqlite.Path));
        Assert.Equal(report.Tables.Count, progress.Reports[^1].TablesDone);
        Assert.Equal(report.Tables.Count, progress.Reports[^1].TablesTotal);
        Assert.Equal(sqlite.Tables(), progress.Reports.Select(item => item.Table).Distinct().Order(StringComparer.Ordinal).ToList());
        Assert.Empty(Directory.GetFiles(harness.CacheDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Migrate_CopiesTheRowsJellyfinSeededInSqlite_InsteadOfTheOnesTheSchemaSeeds()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        sqlite.Execute(
            "INSERT INTO \"BaseItems\" (\"Id\", \"Type\", \"Name\", \"IsFolder\", \"IsInMixedFolder\", \"IsLocked\", \"IsMovie\", \"IsRepeat\", \"IsSeries\", \"IsVirtualItem\") VALUES ('00000000-0000-0000-0000-000000000001', 'PLACEHOLDER', 'Placeholder as SQLite holds it', 0, 0, 0, 0, 0, 0, 0)");
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        var report = await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        var baseItems = report.Tables.Single(table => table.Table == "BaseItems");
        Assert.Equal(SqliteFixture.RowsPerTable + 1, baseItems.SourceRows);
        Assert.Equal(SqliteFixture.RowsPerTable + 1, baseItems.TargetRows);
        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal(await RowsOf(sqlite.Path, "BaseItems"), await RowsOf(connection, "BaseItems", token));
        Assert.Equal("Placeholder as SQLite holds it", await Scalar<string>(connection, "SELECT \"Name\" FROM \"BaseItems\" WHERE \"Id\" = '00000000-0000-0000-0000-000000000001'", token));
    }

    [Fact]
    public async Task Migrate_ConvertsTheStorageTypesOfSqliteToTheirPostgreSqlTypes()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal(KeyframeTicks, await Scalar<long[]>(connection, "SELECT \"KeyframeTicks\" FROM \"KeyframeData\" WHERE \"KeyframeTicks\" IS NOT NULL ORDER BY 1 LIMIT 1", token));
        Assert.Equal(Blurhash, await Scalar<byte[]>(connection, "SELECT \"Blurhash\" FROM \"BaseItemImageInfos\" WHERE \"Blurhash\" IS NOT NULL ORDER BY \"Path\" LIMIT 1", token));
        var created = await Scalar<DateTime>(connection, "SELECT min(\"DateCreated\") FROM \"ActivityLogs\"", token);
        Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(1234560), created);
        Assert.Equal(DateTimeKind.Utc, created.Kind);
        Assert.True(await Scalar<bool>(connection, "SELECT bool_or(\"IsFolder\") FROM \"BaseItems\"", token));
    }

    [Fact]
    public async Task Migrate_LeavesTheTargetReadyForJellyfin_SchemaHistorySequencesAndConstraints()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        await using var context = target.CreateContext();
        var applied = await context.Database.GetAppliedMigrationsAsync(token);
        var expected = Jellyfin124CodeMigrations.SeededIds.Append("20261019201432_InitialCreate").Order(StringComparer.Ordinal);
        Assert.Equal(expected, applied.Order(StringComparer.Ordinal));
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(token));

        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal(0L, await Scalar<long>(connection, "SELECT count(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%FixtureOne' OR \"MigrationId\" LIKE '%FixtureTwo' OR \"MigrationId\" LIKE '%MakeOwnerIdIndexesPartial'", token));
        Assert.Equal("12.4.0", await Scalar<string>(connection, "SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%MigrateRatingLevels'", token));

        // Identity sequences continue after the copied ids, so Jellyfin's next insert does not collide.
        var next = await Scalar<long>(connection, "SELECT nextval(pg_get_serial_sequence('\"ActivityLogs\"', 'Id'))", token);
        Assert.True(next > SqliteFixture.RowsPerTable, $"The next ActivityLogs id was {next}.");

        // The deferrable trick used to load rows in any order leaves nothing behind.
        Assert.Equal(0L, await Scalar<long>(connection, "SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND (condeferrable OR NOT convalidated)", token));
        Assert.True(await Scalar<long>(connection, "SELECT count(*) FROM pg_constraint WHERE contype = 'f'", token) > 0);
    }

    [Fact]
    public async Task Migrate_RefusesATargetThatIsNotEmpty_AndChangesNothing()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateDatabaseAsync();
        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        var baseItemsBefore = await Scalar<long>(connection, "SELECT count(*) FROM \"BaseItems\"", token);
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Contains("empty", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(baseItemsBefore, await Scalar<long>(connection, "SELECT count(*) FROM \"BaseItems\"", token));
    }

    [Fact]
    public async Task Migrate_RefusesAnotherSqliteSchemaVersion_AndTouchesNothing()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create(["20240101000000_FixtureOne", "20250101000000_FixtureTwo"]);
        var before = SqliteFixture.Hash(sqlite.Path);
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Contains("20250101000000_FixtureTwo", failure.Message, StringComparison.Ordinal);
        Assert.Contains(FixtureCatalog.Supported, failure.Message, StringComparison.Ordinal);
        await AssertTargetIsEmpty(target, token);
        Assert.Equal(before, SqliteFixture.Hash(sqlite.Path));
    }

    [Fact]
    public async Task Migrate_WhenAValueCannotBeConvertedMidCopy_LeavesPostgreSqlEmptySqliteUntouchedAndNoSnapshot_AndCanBeRetried()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        sqlite.Execute("UPDATE \"ActivityLogs\" SET \"UserId\" = 'not-a-guid' WHERE \"Id\" = 2");
        var before = SqliteFixture.Hash(sqlite.Path);
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Contains("ActivityLogs", failure.Message, StringComparison.Ordinal);
        Assert.Contains("UserId", failure.Message, StringComparison.Ordinal);
        await AssertTargetIsEmpty(target, token);
        Assert.Equal(before, SqliteFixture.Hash(sqlite.Path));
        Assert.Empty(Directory.GetFiles(harness.CacheDirectory, "*", SearchOption.AllDirectories));

        // Nothing was left behind, so after fixing the row the very same target can be migrated.
        sqlite.Execute("UPDATE \"ActivityLogs\" SET \"UserId\" = '6F1E3C4A-0000-0000-0000-000000000001' WHERE \"Id\" = 2");
        var report = await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);
        Assert.Equal(SqliteFixture.RowsPerTable, report.Tables.Single(table => table.Table == "ActivityLogs").TargetRows);
    }

    [Fact]
    public async Task Migrate_WhenRowsReferenceMissingParents_RefusesWithTheTableTheKeyAndTheCount()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        sqlite.Execute("UPDATE \"BaseItemProviders\" SET \"ItemId\" = '6F1E3C4A-0000-0000-0000-0000000000AA' WHERE \"ProviderId\" IN ('v0', 'v1')");
        var before = SqliteFixture.Hash(sqlite.Path);
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Contains("BaseItemProviders", failure.Message, StringComparison.Ordinal);
        Assert.Contains("ItemId", failure.Message, StringComparison.Ordinal);
        Assert.Contains("BaseItems", failure.Message, StringComparison.Ordinal);
        Assert.Contains("2 row", failure.Message, StringComparison.Ordinal);
        await AssertTargetIsEmpty(target, token);
        Assert.Equal(before, SqliteFixture.Hash(sqlite.Path));
        Assert.Empty(Directory.GetFiles(harness.CacheDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Migrate_CopiesTheEdgeValuesOfEveryStorageType()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        sqlite.Execute("UPDATE \"Users\" SET \"RowVersion\" = 4294967295 WHERE rowid = (SELECT min(rowid) FROM \"Users\")");
        sqlite.Execute("UPDATE \"BaseItems\" SET \"CommunityRating\" = 1e999, \"CriticRating\" = -1e999, \"NormalizationGain\" = 3.4028234663852886E+38, \"Size\" = -9223372036854775808 WHERE rowid = (SELECT min(rowid) FROM \"BaseItems\")");
        sqlite.Execute("UPDATE \"AccessSchedules\" SET \"StartHour\" = 1e999, \"EndHour\" = -1e999 WHERE rowid = (SELECT min(rowid) FROM \"AccessSchedules\")");
        sqlite.Execute("UPDATE \"UserData\" SET \"Rating\" = 0.1 WHERE rowid = (SELECT min(rowid) FROM \"UserData\")");
        sqlite.Execute("UPDATE \"ActivityLogs\" SET \"DateCreated\" = '0001-01-01 00:00:00', \"Overview\" = '', \"Name\" = 'héllo \U0001F3AC \"q\" ''s', \"UserId\" = '6f1e3c4a-abcd-ef01-2345-6789abcdef01' WHERE \"Id\" = 1");
        sqlite.Execute("UPDATE \"ActivityLogs\" SET \"DateCreated\" = '9999-12-31 23:59:59.9999999' WHERE \"Id\" = 2");
        sqlite.Execute("UPDATE \"BaseItemImageInfos\" SET \"Blurhash\" = x'' WHERE rowid = (SELECT min(rowid) FROM \"BaseItemImageInfos\")");
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        const string EdgeItem = "FROM \"BaseItems\" WHERE \"Size\" = -9223372036854775808";
        Assert.Equal(4294967295L, await Scalar<long>(connection, "SELECT max(\"RowVersion\") FROM \"Users\"", token));
        Assert.Equal(float.PositiveInfinity, await Scalar<float>(connection, "SELECT \"CommunityRating\" " + EdgeItem, token));
        Assert.Equal(float.NegativeInfinity, await Scalar<float>(connection, "SELECT \"CriticRating\" " + EdgeItem, token));
        Assert.Equal(float.MaxValue, await Scalar<float>(connection, "SELECT \"NormalizationGain\" " + EdgeItem, token));
        Assert.Equal(double.PositiveInfinity, await Scalar<double>(connection, "SELECT max(\"StartHour\") FROM \"AccessSchedules\"", token));
        Assert.Equal(double.NegativeInfinity, await Scalar<double>(connection, "SELECT min(\"EndHour\") FROM \"AccessSchedules\"", token));
        Assert.Equal(1L, await Scalar<long>(connection, "SELECT count(*) FROM \"UserData\" WHERE \"Rating\" = 0.1::double precision", token));
        Assert.Equal(DateTime.MinValue, await Scalar<DateTime>(connection, "SELECT \"DateCreated\" FROM \"ActivityLogs\" WHERE \"Id\" = 1", token));
        Assert.Equal(DateTime.MaxValue, await Scalar<DateTime>(connection, "SELECT \"DateCreated\" FROM \"ActivityLogs\" WHERE \"Id\" = 2", token));
        Assert.Equal(string.Empty, await Scalar<string>(connection, "SELECT \"Overview\" FROM \"ActivityLogs\" WHERE \"Id\" = 1", token));
        Assert.Equal("héllo \U0001F3AC \"q\" 's", await Scalar<string>(connection, "SELECT \"Name\" FROM \"ActivityLogs\" WHERE \"Id\" = 1", token));
        Assert.Equal(Guid.Parse("6F1E3C4A-ABCD-EF01-2345-6789ABCDEF01"), await Scalar<Guid>(connection, "SELECT \"UserId\" FROM \"ActivityLogs\" WHERE \"Id\" = 1", token));
        Assert.Equal(1L, await Scalar<long>(connection, "SELECT count(*) FROM \"BaseItemImageInfos\" WHERE \"Blurhash\" = ''::bytea", token));
    }

    [Fact]
    public async Task Migrate_WhileJellyfinWrites_CopiesCommittedRowsOnly_AndLeavesTheLiveFilesUnchanged()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        await using var writer = sqlite.Open(readOnly: false);
        Assert.Equal("wal", await SqliteScalar<string>(writer, "PRAGMA journal_mode=WAL", token));
        await ExecuteAsync(writer, "PRAGMA wal_autocheckpoint=0", token);
        await ExecuteAsync(writer, "INSERT INTO \"ActivityLogs\" (\"Name\", \"Type\", \"UserId\", \"DateCreated\", \"LogSeverity\", \"RowVersion\") VALUES ('committed-in-wal', 't', '6F1E3C4A-0000-0000-0000-000000000001', '2024-01-01 00:00:00', 1, 1)", token);
        await ExecuteAsync(writer, "BEGIN IMMEDIATE", token);
        await ExecuteAsync(writer, "INSERT INTO \"ActivityLogs\" (\"Name\", \"Type\", \"UserId\", \"DateCreated\", \"LogSeverity\", \"RowVersion\") VALUES ('uncommitted', 't', '6F1E3C4A-0000-0000-0000-000000000001', '2024-01-01 00:00:00', 1, 1)", token);
        var mainBefore = SqliteFixture.Hash(sqlite.Path);
        var walBefore = SqliteFixture.Hash(sqlite.Path + "-wal");
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        Assert.Equal(mainBefore, SqliteFixture.Hash(sqlite.Path));
        Assert.Equal(walBefore, SqliteFixture.Hash(sqlite.Path + "-wal"));
        await ExecuteAsync(writer, "COMMIT", token);
        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal(1L, await Scalar<long>(connection, "SELECT count(*) FROM \"ActivityLogs\" WHERE \"Name\" = 'committed-in-wal'", token));
        Assert.Equal(0L, await Scalar<long>(connection, "SELECT count(*) FROM \"ActivityLogs\" WHERE \"Name\" = 'uncommitted'", token));
        Assert.Equal(SqliteFixture.RowsPerTable + 1L, await Scalar<long>(connection, "SELECT count(*) FROM \"ActivityLogs\"", token));
    }

    [Fact]
    public async Task Migrate_WhenTheTargetIsFilledAfterTheCheck_FailsAndKeepsItsRows()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateDatabaseAsync();
        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        await ExecuteAsync(connection, "INSERT INTO \"BaseItems\" (\"Id\", \"Type\", \"Name\", \"IsFolder\", \"IsInMixedFolder\", \"IsLocked\", \"IsMovie\", \"IsRepeat\", \"IsSeries\", \"IsVirtualItem\") VALUES ('11111111-1111-1111-1111-111111111111', 'user', 'user data', false, false, false, false, false, false, false)", token);
        var before = await Scalar<long>(connection, "SELECT count(*) FROM \"BaseItems\"", token);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        await Assert.ThrowsAnyAsync<Exception>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Equal(before, await Scalar<long>(connection, "SELECT count(*) FROM \"BaseItems\"", token));
        Assert.Equal("user data", await Scalar<string>(connection, "SELECT \"Name\" FROM \"BaseItems\" WHERE \"Id\" = '11111111-1111-1111-1111-111111111111'", token));
    }

    [Fact]
    public async Task Migrate_WhenTheTargetHoldsAnUnrelatedTable_FailsAndKeepsItsRows()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateEmptyDatabaseAsync();
        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        await ExecuteAsync(connection, "CREATE TABLE keepme (x int); INSERT INTO keepme VALUES (1), (2)", token);
        using var harness = new MigratorHarness(sqlite, MigratorHarness.CheckerReturning(MigratorHarness.UsableEmptyTarget()));

        await Assert.ThrowsAnyAsync<Exception>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Equal(2L, await Scalar<long>(connection, "SELECT count(*) FROM keepme", token));
        Assert.Equal(1L, await Scalar<long>(connection, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'", token));
    }

    [Fact]
    public async Task Migrate_RefusesASqliteTableThePluginSchemaDoesNotHave_InsteadOfSkippingIt()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        sqlite.Execute("CREATE TABLE \"PluginExtra\" (x INTEGER); INSERT INTO \"PluginExtra\" VALUES (1)");
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, token));

        Assert.Contains("PluginExtra", failure.Message, StringComparison.Ordinal);
        await AssertTargetIsEmpty(target, token);
    }

    [Fact]
    public async Task RefreshStatistics_GathersStatisticsForTheMigratedTables()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());
        await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        await harness.Migrator.RefreshStatisticsAsync(target.ConnectionString, token);

        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal((float)SqliteFixture.RowsPerTable, await Scalar<float>(connection, "SELECT reltuples FROM pg_class WHERE relname = 'ActivityLogs'", token));
    }

    [Fact]
    public async Task Migrate_DoesNotCopyACodeMigrationThisJellyfinRetired()
    {
        var token = TestContext.Current.CancellationToken;
        using var sqlite = SqliteFixture.Create();
        sqlite.Execute("INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('20250420190000_RemoveDuplicatePlaylistChildren', '10.11.11')");
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());

        await harness.Migrator.MigrateAsync(target.ConnectionString, null, token);

        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal(0L, await Scalar<long>(connection, "SELECT count(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '20250420190000_RemoveDuplicatePlaylistChildren'", token));
        Assert.Equal(Jellyfin124CodeMigrations.SeededIds.Count + 1L, await Scalar<long>(connection, "SELECT count(*) FROM \"__EFMigrationsHistory\"", token));
    }

    [Fact]
    public async Task Migrate_WhenCancelled_LeavesPostgreSqlEmptyAndNoSnapshot()
    {
        using var sqlite = SqliteFixture.Create();
        var target = await fixture.CreateEmptyDatabaseAsync();
        using var harness = new MigratorHarness(sqlite, new ConnectionChecker());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.Migrator.MigrateAsync(target.ConnectionString, null, cancelled.Token));

        await AssertTargetIsEmpty(target, TestContext.Current.CancellationToken);
        Assert.Empty(Directory.GetFiles(harness.CacheDirectory, "*", SearchOption.AllDirectories));
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Statements come from the tests.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Statements come from the tests.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task<T> SqliteScalar<T>(SqliteConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Statements come from the tests.
        command.CommandText = sql;
#pragma warning restore CA2100
        return (T)(await command.ExecuteScalarAsync(token))!;
    }

    private static async Task<T> Scalar<T>(NpgsqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Statements come from the tests.
        command.CommandText = sql;
#pragma warning restore CA2100
        return (T)(await command.ExecuteScalarAsync(token))!;
    }

    private static async Task<List<string>> RowsOf(string sqlitePath, string table)
    {
        var connection = SqliteFixture.OpenFile(sqlitePath, readOnly: true);
        await using (connection)
        {
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Table names come from the fixture.
            command.CommandText = $"SELECT * FROM \"{table}\"";
#pragma warning restore CA2100
            var types = await PostgreSqlColumnTypes(table);
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).OrderBy(reader.GetName, StringComparer.Ordinal).Select(i => reader.GetName(i) + "=" + ExpectedFromSqlite(reader.IsDBNull(i) ? null : reader.GetValue(i), types[reader.GetName(i)]))));
            }

            return rows.Order(StringComparer.Ordinal).ToList();
        }
    }

    private static async Task<List<string>> RowsOf(NpgsqlConnection connection, string table, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Table names come from the fixture.
        command.CommandText = $"SELECT * FROM \"{table}\"";
#pragma warning restore CA2100
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).OrderBy(reader.GetName, StringComparer.Ordinal).Select(i => reader.GetName(i) + "=" + FromPostgreSql(reader.IsDBNull(i) ? null : reader.GetValue(i)))));
        }

        return rows.Order(StringComparer.Ordinal).ToList();
    }

    // The PostgreSQL type of every column, read from this plugin's own migration so the expectation does not depend on the copier.
    private static async Task<Dictionary<string, string>> PostgreSqlColumnTypes(string table)
    {
        await using var context = new Jellyfin.Plugin.Pgsql.Database.PostgreSqlDesignTimeDbContextFactory().CreateDbContext([]);
        var entity = context.Model.GetEntityTypes().Single(e => e.GetTableName() == table);
        await Task.CompletedTask;
        return entity.GetProperties().ToDictionary(
            property => property.GetColumnName(),
            property => (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType).Name);
    }

    private static string ExpectedFromSqlite(object? raw, string clrType) => raw is null ? "NULL" : clrType switch
    {
        "Guid" => Guid.Parse((string)raw).ToString("D"),
        "DateTime" => ToPostgreSqlPrecision(DateTime.Parse((string)raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)).ToString("O", CultureInfo.InvariantCulture),
        "Boolean" => ((long)raw != 0).ToString(),
        "Byte[]" => Convert.ToHexString((byte[])raw),
        "ICollection`1" => string.Join(",", JsonSerializer.Deserialize<long[]>((string)raw)!),
        "Single" or "Double" => Convert.ToDouble(raw, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture),
        "String" => (string)raw,
        _ => Convert.ToInt64(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
    };

    // timestamptz keeps microseconds; SQLite's text keeps 100 ns ticks, and the sub-microsecond digit cannot be stored.
    private static DateTime ToPostgreSqlPrecision(DateTime value) => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    private static string FromPostgreSql(object? value) => value switch
    {
        null => "NULL",
        Guid guid => guid.ToString("D"),
        DateTime time => time.Kind == DateTimeKind.Utc ? time.ToString("O", CultureInfo.InvariantCulture) : "NOT-UTC:" + time.ToString("O", CultureInfo.InvariantCulture),
        bool flag => flag.ToString(),
        byte[] bytes => Convert.ToHexString(bytes),
        long[] ticks => string.Join(",", ticks),
        float single => ((double)single).ToString("R", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        string text => text,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
    };

    private async Task AssertTargetIsEmpty(TestDatabase target, CancellationToken token)
    {
        await using var connection = await fixture.OpenAdminConnectionAsync(target.DatabaseName);
        Assert.Equal(0L, await Scalar<long>(connection, "SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')", token));
    }

    private sealed class RecordingProgress : IProgress<MigrationProgress>
    {
        public List<MigrationProgress> Reports { get; } = [];

        public void Report(MigrationProgress value) => Reports.Add(value);
    }
}
