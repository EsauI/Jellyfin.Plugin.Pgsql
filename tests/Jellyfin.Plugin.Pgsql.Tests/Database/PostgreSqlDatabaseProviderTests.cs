using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Plugin.Pgsql.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.Database;

public class PostgreSqlDatabaseProviderTests
{
    private const string ValidConnectionString = "Host=db.example;Port=5433;Database=jellyfin;Username=jf;Password=s3cret-value";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Initialise_BlankConnectionString_ThrowsActionableError(string? connectionString)
    {
        var provider = CreateProvider();
        var configuration = CreateConfiguration(connectionString);

        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.Initialise(new DbContextOptionsBuilder(), configuration));

        Assert.Contains("database.xml", exception.Message, StringComparison.Ordinal);
        Assert.Contains("CustomProviderOptions/ConnectionString", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Initialise_MissingCustomProviderOptions_ThrowsActionableError()
    {
        var provider = CreateProvider();
        var configuration = new DatabaseConfigurationOptions { DatabaseType = "PLUGIN_PROVIDER" };

        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.Initialise(new DbContextOptionsBuilder(), configuration));

        Assert.Contains("CustomProviderOptions/ConnectionString", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Initialise_InvalidConnectionString_ThrowsWithoutLeakingIt()
    {
        var provider = CreateProvider();
        var configuration = CreateConfiguration("this is not a connection string;Password=topsecret");

        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.Initialise(new DbContextOptionsBuilder(), configuration));

        Assert.Contains("not a valid PostgreSQL connection string", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Initialise_DatabaseNameLongerThan63Bytes_Throws()
    {
        var provider = CreateProvider();
        var configuration = CreateConfiguration("Host=localhost;Database=" + new string('x', 64));

        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.Initialise(new DbContextOptionsBuilder(), configuration));

        Assert.Contains("63 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Initialise_WithoutDatabase_UsesTheUsernameAsPostgreSqlDoes()
    {
        var provider = CreateProvider();
        var builder = new DbContextOptionsBuilder();

        provider.Initialise(builder, CreateConfiguration("Host=db.example;Username=jf"));

        var configured = new NpgsqlConnectionStringBuilder(
            builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString);
        Assert.Equal("jf", configured.Database);
    }

    [Fact]
    public void Initialise_WithoutDatabaseOrUsername_ThrowsAskingForTheDatabase()
    {
        var provider = CreateProvider();
        var configuration = CreateConfiguration("Host=db.example");

        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.Initialise(new DbContextOptionsBuilder(), configuration));

        Assert.Contains("Database", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Initialise_ValidConnectionString_ConfiguresNpgsqlWithPluginMigrationsAssembly()
    {
        var provider = CreateProvider();
        var builder = new DbContextOptionsBuilder();

        provider.Initialise(builder, CreateConfiguration(ValidConnectionString));

        var npgsql = builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single();
        Assert.Contains("db.example", npgsql.ConnectionString, StringComparison.Ordinal);
        Assert.Contains("5433", npgsql.ConnectionString, StringComparison.Ordinal);
        Assert.Same(typeof(PostgreSqlDatabaseProvider).Assembly, npgsql.MigrationsAssemblyObject);
    }

    [Fact]
    public void Initialise_IgnoresTheWarningsJellyfinsSqliteProviderIgnores()
    {
        var provider = CreateProvider();
        var builder = new DbContextOptionsBuilder();

        provider.Initialise(builder, CreateConfiguration(ValidConnectionString));

        var warnings = builder.Options.FindExtension<CoreOptionsExtension>()!.WarningsConfiguration;
        Assert.Equal(WarningBehavior.Ignore, warnings.GetBehavior(RelationalEventId.NonTransactionalMigrationOperationWarning));
        Assert.Equal(WarningBehavior.Ignore, warnings.GetBehavior(RelationalEventId.MultipleCollectionIncludeWarning));
        Assert.Null(warnings.GetBehavior(CoreEventId.FirstWithoutOrderByAndFilterWarning));
        Assert.Equal(WarningBehavior.Throw, warnings.GetBehavior(RelationalEventId.PendingModelChangesWarning));
    }

    [Theory]
    [InlineData(ValidConnectionString)]
    [InlineData(ValidConnectionString + ";Timezone=Europe/Madrid")]
    public void Initialise_AnyConfiguredTimezone_PinsTheSessionTimeZoneToUtc(string connectionString)
    {
        var provider = CreateProvider();
        var builder = new DbContextOptionsBuilder();

        provider.Initialise(builder, CreateConfiguration(connectionString));

        var configured = new NpgsqlConnectionStringBuilder(
            builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString);
        Assert.Equal("UTC", configured.Timezone);
    }

    [Theory]
    [InlineData(";Timezone=Europe/Madrid", "Europe/Madrid")]
    [InlineData(";Options=-c TimeZone=Asia/Tokyo", "Asia/Tokyo")]
    [InlineData(";Options='-c timezone=Asia/Tokyo -c statement_timeout=0'", "Asia/Tokyo")]
    public void Initialise_NonUtcTimeZone_WarnsOnceNamingOnlyTheReplacedZone(string timeZone, string zoneName)
    {
        var logger = new RecordingLogger();
        var provider = new PostgreSqlDatabaseProvider(logger);

        provider.Initialise(new DbContextOptionsBuilder(), CreateConfiguration(ValidConnectionString + timeZone));

        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning).Message;
        Assert.Equal(
            $"The PostgreSQL session time zone was set to UTC instead of the configured '{zoneName}' because Jellyfin stores dates in UTC",
            warning);
        Assert.DoesNotContain("s3cret-value", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("db.example", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(";Timezone=UTC")]
    [InlineData(";Timezone=utc;Options=-c TimeZone=Etc/UTC")]
    public void Initialise_UtcOrNoTimeZone_LogsNoWarning(string timeZone)
    {
        var logger = new RecordingLogger();
        var provider = new PostgreSqlDatabaseProvider(logger);

        provider.Initialise(new DbContextOptionsBuilder(), CreateConfiguration(ValidConnectionString + timeZone));

        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Theory]
    [InlineData("", "-c jit=off")]
    [InlineData(";Options=-c search_path=media", "-c search_path=media -c jit=off")]
    [InlineData(";Options='-c jit=on -c statement_timeout=0'", "-c jit=on -c statement_timeout=0 -c jit=off")]
    public void Initialise_AnyOptions_AppendsJitOffAfterTheConfiguredOptions(string options, string expected)
    {
        var provider = CreateProvider();
        var builder = new DbContextOptionsBuilder();

        provider.Initialise(builder, CreateConfiguration(ValidConnectionString + options));

        var configured = new NpgsqlConnectionStringBuilder(
            builder.Options.Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString);
        Assert.Equal(expected, configured.Options);
        Assert.Equal("UTC", configured.Timezone);
    }

    [Theory]
    [InlineData(";Options=-c jit=on")]
    [InlineData(";Options=-c jit=tr")]
    [InlineData(";Options=-c jit=y")]
    [InlineData(";Options=-c jit=1")]
    [InlineData(";Options='--JIT=true -c statement_timeout=0'")]
    public void Initialise_JitTurnedOn_WarnsOnceNamingOnlyTheSetting(string options)
    {
        var logger = new RecordingLogger();
        var provider = new PostgreSqlDatabaseProvider(logger);

        provider.Initialise(new DbContextOptionsBuilder(), CreateConfiguration(ValidConnectionString + options));

        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning).Message;
        Assert.Equal(
            "The PostgreSQL setting 'jit' was turned off instead of the configured value because JIT compilation makes Jellyfin's large queries slow and memory-hungry",
            warning);
        Assert.DoesNotContain("s3cret-value", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("db.example", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(";Options=-c jit=off")]
    [InlineData(";Options=-c jit=OF")]
    [InlineData(";Options=-c jit=f")]
    [InlineData(";Options=-c jit=fals")]
    [InlineData(";Options=-c jit=n")]
    [InlineData(";Options=-c jit=0")]
    [InlineData(";Options='-c jit=false -c jit_above_cost=0'")]
    [InlineData(";Options=\"-c jit='on'\"")]
    [InlineData(";Options=-c jit=o")]
    [InlineData(";Options='-c jit=on -c jit=off'")]
    public void Initialise_JitOffOrNotABoolean_LogsNoWarning(string options)
    {
        var logger = new RecordingLogger();
        var provider = new PostgreSqlDatabaseProvider(logger);

        provider.Initialise(new DbContextOptionsBuilder(), CreateConfiguration(ValidConnectionString + options));

        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public void OnModelCreating_SetsNoDatabaseLevelCollation()
    {
        var model = BuildModel(CreateProvider());

        Assert.Null(model.GetCollation());
        Assert.Null(model.FindAnnotation("Relational:Collation"));
    }

    [Fact]
    public void ConfigureConventions_AppliesUtcConverterToDateTimeAndNullableDateTime()
    {
        var model = BuildModel(CreateProvider());
        var entity = model.FindEntityType(typeof(Sample))!;

        Assert.IsType<UtcDateTimeConverter>(entity.FindProperty(nameof(Sample.Created))!.GetValueConverter());
        Assert.IsType<UtcDateTimeConverter>(entity.FindProperty(nameof(Sample.Updated))!.GetValueConverter());
    }

    [Fact]
    public async Task BackupOperations_BeforeInitialise_FailWithActionableError()
    {
        var provider = CreateProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.MigrationBackupFast(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.RestoreBackupFast("20260101000000", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.DeleteBackup("20260101000000"));
    }

    private static PostgreSqlDatabaseProvider CreateProvider() => new(NullLogger<PostgreSqlDatabaseProvider>.Instance);

    private static DatabaseConfigurationOptions CreateConfiguration(string? connectionString) => new()
    {
        DatabaseType = "PLUGIN_PROVIDER",
        CustomProviderOptions = new CustomDatabaseOptions
        {
            PluginName = Plugin.PluginName,
            PluginAssembly = "Jellyfin.Plugin.Pgsql",
            ConnectionString = connectionString!,
        },
    };

    private static IModel BuildModel(PostgreSqlDatabaseProvider provider)
    {
        var builder = new DbContextOptionsBuilder<SampleContext>();
        provider.Initialise(builder, CreateConfiguration(ValidConnectionString));
        using var context = new SampleContext(builder.Options, provider);
        return context.GetService<IDesignTimeModel>().Model;
    }

    private sealed class RecordingLogger : ILogger<PostgreSqlDatabaseProvider>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    [SuppressMessage("Performance", "CA1812", Justification = "Only instantiated by EF Core.")]
    private sealed class Sample
    {
        public int Id { get; set; }

        public DateTime Created { get; set; }

        public DateTime? Updated { get; set; }
    }

    private sealed class SampleContext(DbContextOptions<SampleContext> options, PostgreSqlDatabaseProvider provider) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            provider.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Sample>();
        }

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            provider.ConfigureConventions(configurationBuilder);
        }
    }
}
