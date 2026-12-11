using System.Threading.Tasks;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using Jellyfin.Plugin.Pgsql.Tests.Database;
using Npgsql;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

[Trait("Category", "Integration")]
[Collection(PostgreSqlFixtureDefinition.Name)]
public sealed class ImportSessionTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task ImportTarget_DatabaseDefaultJitOn_SessionHasJitOffAndUtc()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await fixture.CreateEmptyDatabaseAsync();
        await fixture.SetDatabaseDefaultAsync(database.DatabaseName, "jit", "on");
        await fixture.SetDatabaseDefaultAsync(database.DatabaseName, "timezone", "Europe/Madrid");
        await using (var admin = await fixture.OpenAdminConnectionAsync(database.DatabaseName))
        await using (var create = admin.CreateCommand())
        {
            // The view has one row only in a session with the settings the import needs.
            create.CommandText = "CREATE VIEW session_check AS SELECT 1 WHERE current_setting('jit') = 'off' AND current_setting('TimeZone') = 'UTC'";
            await create.ExecuteNonQueryAsync(token);
        }

        var connectionString = database.ConnectionString + ";Options=-c jit=on";
        await using var target = await PostgreSqlImportTarget.BeginAsync(connectionString, token);

        Assert.Equal(1, await target.CountRowsAsync("session_check", token));
    }
}
