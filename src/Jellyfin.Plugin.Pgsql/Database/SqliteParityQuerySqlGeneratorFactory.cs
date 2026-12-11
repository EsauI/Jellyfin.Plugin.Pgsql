using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
#pragma warning disable EF1001 // Npgsql exposes the configured server version only in an internal namespace.
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// Creates <see cref="SqliteParityQuerySqlGenerator"/> in place of Npgsql's generator.
/// </summary>
/// <param name="dependencies">The generator dependencies.</param>
/// <param name="typeMappingSource">The provider's type mappings.</param>
/// <param name="npgsqlOptions">Npgsql's options, which carry the PostgreSQL version.</param>
internal sealed class SqliteParityQuerySqlGeneratorFactory(
    QuerySqlGeneratorDependencies dependencies,
    IRelationalTypeMappingSource typeMappingSource,
    INpgsqlSingletonOptions npgsqlOptions) : IQuerySqlGeneratorFactory
{
    /// <inheritdoc/>
    public QuerySqlGenerator Create() => new SqliteParityQuerySqlGenerator(dependencies, typeMappingSource, npgsqlOptions.PostgresVersion);
}
