using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Plugin.Pgsql.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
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
    private const string ConnectionString = "Host=db.example;Database=jellyfin;Password=s3cret-value";

    [Fact]
    public void Initialise_PgOptionsEnvironmentWithoutOptions_KeepsItBeforeJitOff()
    {
        var (configured, _) = InitialiseWithPgOptions("-c search_path=media");

        Assert.Equal("-c search_path=media -c jit=off", configured.Options);
    }

    [Fact]
    public void Initialise_PgOptionsEnvironmentTurnsJitOn_WarnsOnce()
    {
        var (configured, warnings) = InitialiseWithPgOptions("-c jit=on");

        Assert.Equal("-c jit=on -c jit=off", configured.Options);
        Assert.Equal(
            "The PostgreSQL setting 'jit' was turned off instead of the configured value because JIT compilation makes Jellyfin's large queries slow and memory-hungry",
            Assert.Single(warnings));
    }

    private static (NpgsqlConnectionStringBuilder Configured, IReadOnlyList<string> Warnings) InitialiseWithPgOptions(string pgOptions)
    {
        var previous = Environment.GetEnvironmentVariable("PGOPTIONS");
        Environment.SetEnvironmentVariable("PGOPTIONS", pgOptions);
        try
        {
            var logger = new RecordingLogger();
            var builder = new DbContextOptionsBuilder();
            new PostgreSqlDatabaseProvider(logger).Initialise(builder, new DatabaseConfigurationOptions
            {
                DatabaseType = "PLUGIN_PROVIDER",
                CustomProviderOptions = new CustomDatabaseOptions
                {
                    PluginName = Plugin.PluginName,
                    PluginAssembly = "Jellyfin.Plugin.Pgsql",
                    ConnectionString = ConnectionString,
                },
            });

            var configured = new NpgsqlConnectionStringBuilder(
                builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString);
            return (configured, logger.Warnings);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PGOPTIONS", previous);
        }
    }

    private sealed class RecordingLogger : ILogger<PostgreSqlDatabaseProvider>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
