using System;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Plugin.Pgsql.Tests.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

/// <summary>
/// Loads the plugin the way Jellyfin's PluginManager does: into its own load context, with host assemblies shared.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PostgreSqlFixtureDefinition.Name)]
public sealed class PluginLoadContextTests(PostgreSqlFixture fixture)
{
    private const string ImportTargetType = "Jellyfin.Plugin.Pgsql.SqliteImport.PostgreSqlImportTarget";

    [Fact]
    public void TheModel_FromAPluginInItsOwnLoadContext_TakesItsMigrationsFromThatCopy()
    {
        var context = new PluginOnlyLoadContext();
        try
        {
            var plugin = context.LoadFromAssemblyPath(typeof(Plugin).Assembly.Location);
            var factory = plugin.GetType("Jellyfin.Plugin.Pgsql.Database.PostgreSqlDesignTimeDbContextFactory", throwOnError: true)!;
            var create = factory.GetMethod("CreateDbContext")!;

            using var dbContext = (JellyfinDbContext)create.Invoke(Activator.CreateInstance(factory, nonPublic: true), [Array.Empty<string>()])!;

            Assert.NotSame(typeof(Plugin).Assembly, plugin);
            Assert.Same(plugin, dbContext.GetService<IMigrationsAssembly>().Assembly);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task CreateSchema_FromAPluginInItsOwnLoadContext_AppliesTheBaselineMigration()
    {
        var token = TestContext.Current.CancellationToken;
        var target = await fixture.CreateEmptyDatabaseAsync();
        var context = new PluginOnlyLoadContext();
        try
        {
            var importTarget = context.LoadFromAssemblyPath(typeof(Plugin).Assembly.Location).GetType(ImportTargetType, throwOnError: true)!;
            var begin = (Task)importTarget.GetMethod("BeginAsync")!.Invoke(null, [target.ConnectionString, token])!;
            await begin;
            var instance = begin.GetType().GetProperty("Result")!.GetValue(begin)!;
            await using (((IAsyncDisposable)instance).ConfigureAwait(false))
            {
                await (Task)importTarget.GetMethod("CreateSchemaAsync")!.Invoke(instance, [token])!;
                await (Task)importTarget.GetMethod("CommitAsync")!.Invoke(instance, [token])!;
            }

            await using var dbContext = target.CreateContext();
            Assert.Contains("20261019201432_InitialCreate", await dbContext.Database.GetAppliedMigrationsAsync(token));
        }
        finally
        {
            context.Unload();
        }
    }

    // Like Jellyfin's PluginLoadContext: the plugin's own file here, everything else from the default context.
    private sealed class PluginOnlyLoadContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
