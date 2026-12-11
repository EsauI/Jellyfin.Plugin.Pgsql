using System;
using System.Linq;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Plugin.Pgsql.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.Database;

/// <summary>
/// Npgsql falls back to <c>PGOPTIONS</c> only when <c>Options</c> is unset, so setting <c>Options</c> must keep it.
/// </summary>
[CollectionDefinition(nameof(PgOptionsEnvironmentTests), DisableParallelization = true)]
[Collection(nameof(PgOptionsEnvironmentTests))]
public sealed class PgOptionsEnvironmentTests
{
    [Fact]
    public void Initialise_PgOptionsEnvironmentWithoutOptions_KeepsItBeforeJitOff()
    {
        var previous = Environment.GetEnvironmentVariable("PGOPTIONS");
        Environment.SetEnvironmentVariable("PGOPTIONS", "-c search_path=media");
        try
        {
            var builder = new DbContextOptionsBuilder();
            new PostgreSqlDatabaseProvider(NullLogger<PostgreSqlDatabaseProvider>.Instance).Initialise(builder, new DatabaseConfigurationOptions
            {
                DatabaseType = "PLUGIN_PROVIDER",
                CustomProviderOptions = new CustomDatabaseOptions
                {
                    PluginName = Plugin.PluginName,
                    PluginAssembly = "Jellyfin.Plugin.Pgsql",
                    ConnectionString = "Host=db.example;Database=jellyfin",
                },
            });

            var configured = new NpgsqlConnectionStringBuilder(
                builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString);
            Assert.Equal("-c search_path=media -c jit=off", configured.Options);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PGOPTIONS", previous);
        }
    }
}
