using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Reads the migration ids of the running Jellyfin; a set is <see langword="null"/> when its assembly cannot be inspected.
/// </summary>
public sealed class HostSqliteMigrationCatalog : ISqliteMigrationCatalog
{
    private const string ProviderAssemblyName = "Jellyfin.Database.Providers.Sqlite";
    private const string CodeMigrationAttributeName = "Jellyfin.Server.Migrations.JellyfinMigrationAttribute";

    // Jellyfin's CodeMigration.BuildCodeMigrationId.
    private const string CodeMigrationOrderFormat = "yyyyMMddHHmmsss";

    private readonly Func<Assembly?> _findProviderAssembly;
    private readonly Func<Assembly?> _findServerAssembly;

    /// <summary>
    /// Initializes a new instance of the <see cref="HostSqliteMigrationCatalog"/> class.
    /// </summary>
    public HostSqliteMigrationCatalog()
        : this(FindProviderAssembly, FindServerAssembly)
    {
    }

    internal HostSqliteMigrationCatalog(Func<Assembly?> findProviderAssembly, Func<Assembly?> findServerAssembly)
    {
        ArgumentNullException.ThrowIfNull(findProviderAssembly);
        ArgumentNullException.ThrowIfNull(findServerAssembly);
        _findProviderAssembly = findProviderAssembly;
        _findServerAssembly = findServerAssembly;
    }

    /// <inheritdoc />
    public IReadOnlySet<string>? GetSqliteEfMigrationIds()
        => ReadIds(_findProviderAssembly, type => type.GetCustomAttribute<MigrationAttribute>()?.Id);

    /// <inheritdoc />
    public IReadOnlySet<string>? GetCodeMigrationIds()
        => ReadIds(_findServerAssembly, CodeMigrationIdOf);

    private static HashSet<string>? ReadIds(Func<Assembly?> findAssembly, Func<Type, string?> idOf)
    {
        Type[] types;
        try
        {
            var assembly = findAssembly();
            if (assembly is null)
            {
                return null;
            }

            types = assembly.GetTypes();
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = [.. ex.Types.OfType<Type>()];
        }

        var ids = types.Select(idOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return ids.Count == 0 ? null : ids;
    }

    private static string? CodeMigrationIdOf(Type type)
    {
        var attribute = type.CustomAttributes.FirstOrDefault(data => data.AttributeType.FullName == CodeMigrationAttributeName);
        if (attribute is null || attribute.ConstructorArguments is not [{ Value: string order }, { Value: string name }, ..])
        {
            return null;
        }

        return DateTime.Parse(order, CultureInfo.InvariantCulture).ToString(CodeMigrationOrderFormat, CultureInfo.InvariantCulture) + "_" + name;
    }

    private static Assembly FindProviderAssembly()
        => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => assembly.GetName().Name == ProviderAssemblyName)
            ?? Assembly.Load(ProviderAssemblyName);

    private static Assembly? FindServerAssembly()
        => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => !assembly.IsDynamic && assembly.GetType(CodeMigrationAttributeName, throwOnError: false) is not null);
}
