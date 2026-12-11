using System.Collections.Generic;
using Jellyfin.Plugin.Pgsql.SqliteImport;
using Jellyfin.Plugin.Pgsql.Tests.Database;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

/// <summary>
/// A migration catalog with synthetic EF ids and the code migrations of Jellyfin 12.4.
/// </summary>
internal sealed class FixtureCatalog(IReadOnlySet<string>? efIds, IReadOnlySet<string>? codeIds) : ISqliteMigrationCatalog
{
    public const string Supported = "20261002210711_MakeOwnerIdIndexesPartial";

    public const string FutureMigration = "20270101000000_FromAFutureJellyfin";

    public static readonly string[] EfIds =
    [
        "20240101000000_FixtureOne",
        "20250101000000_FixtureTwo",
        Supported,
        FutureMigration,
    ];

    public FixtureCatalog(IReadOnlySet<string>? efIds)
        : this(efIds, CodeIds)
    {
    }

    public static IReadOnlySet<string> CodeIds { get; } = new HashSet<string>(Jellyfin124CodeMigrations.SeededIds);

    public static FixtureCatalog Default { get; } = new(new HashSet<string>(EfIds));

    public IReadOnlySet<string>? GetSqliteEfMigrationIds() => efIds;

    public IReadOnlySet<string>? GetCodeMigrationIds() => codeIds;
}
