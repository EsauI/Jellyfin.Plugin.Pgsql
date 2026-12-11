using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// Registers the translators and SQL generator that give Jellyfin's SQLite-written queries SQLite's results on PostgreSQL.
/// </summary>
internal sealed class SqliteQueryParityExtension : IDbContextOptionsExtension
{
    /// <inheritdoc/>
    public DbContextOptionsExtensionInfo Info => field ??= new ExtensionInfo(this);

    /// <inheritdoc/>
    public void ApplyServices(IServiceCollection services)
    {
        // Plugin translators are consulted before the provider's own, so these win over Npgsql's.
        services.AddScoped<IMethodCallTranslatorPlugin, CaseInsensitiveLikeTranslatorPlugin>();
        services.AddScoped<IAggregateMethodCallTranslatorPlugin, UuidMinMaxTranslatorPlugin>();
        services.Replace(ServiceDescriptor.Singleton<IQuerySqlGeneratorFactory, SqliteParityQuerySqlGeneratorFactory>());
    }

    /// <inheritdoc/>
    public void Validate(IDbContextOptions options)
    {
    }

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => false;

        public override string LogFragment => "using SQLite query parity ";

        // The extension has no state, so every instance yields the same services and shares one cached provider.
        public override int GetServiceProviderHashCode() => typeof(SqliteQueryParityExtension).GetHashCode();

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            ArgumentNullException.ThrowIfNull(debugInfo);
            debugInfo["Pgsql:SqliteQueryParity"] = "1";
        }
    }
}
