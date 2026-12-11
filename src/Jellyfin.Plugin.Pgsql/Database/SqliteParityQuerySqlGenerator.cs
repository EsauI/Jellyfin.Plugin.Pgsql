using System;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
#pragma warning disable EF1001 // Npgsql exposes its SQL generator only in an internal namespace.
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Internal;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// Npgsql's SQL generator with SQLite's semantics where Jellyfin relies on them: NULL orders as the smallest value
/// (<c>ASC NULLS FIRST</c>, <c>DESC NULLS LAST</c>), and <see cref="DateTime.MinValue"/> in date arithmetic is <c>0001-01-01</c>.
/// </summary>
/// <param name="dependencies">The generator dependencies.</param>
/// <param name="typeMappingSource">The provider's type mappings.</param>
/// <param name="postgresVersion">The PostgreSQL version Npgsql generates SQL for.</param>
internal sealed class SqliteParityQuerySqlGenerator(
    QuerySqlGeneratorDependencies dependencies,
    IRelationalTypeMappingSource typeMappingSource,
    Version postgresVersion)
    : NpgsqlQuerySqlGenerator(dependencies, typeMappingSource, reverseNullOrderingEnabled: false, postgresVersion)
{
    /// <inheritdoc/>
    protected override Expression VisitOrdering(OrderingExpression ordering)
    {
        ArgumentNullException.ThrowIfNull(ordering);

        var visited = base.VisitOrdering(ordering);

        // Skipped where NULL cannot occur, so a btree index can still serve the ordering.
        if (ordering.Expression is not (ColumnExpression { IsNullable: false } or SqlConstantExpression { Value: not null }))
        {
            Sql.Append(ordering.IsAscending ? " NULLS FIRST" : " NULLS LAST");
        }

        return visited;
    }

    /// <inheritdoc/>
    protected override Expression VisitSqlBinary(SqlBinaryExpression binary)
    {
        ArgumentNullException.ThrowIfNull(binary);

        if (binary.OperatorType is not (ExpressionType.Add or ExpressionType.Subtract))
        {
            return base.VisitSqlBinary(binary);
        }

        // Npgsql writes DateTime.MinValue as '-infinity', which interval arithmetic cannot move; stored values keep that mapping.
        return base.VisitSqlBinary(binary.Update(AsYearOne(binary.Left), AsYearOne(binary.Right)));
    }

    private static SqlExpression AsYearOne(SqlExpression operand)
    {
        if (operand is not SqlConstantExpression { Value: DateTime value, TypeMapping: { } mapping } || value != DateTime.MinValue)
        {
            return operand;
        }

        return new SqlFragmentExpression($"CAST('0001-01-01 00:00:00Z' AS {mapping.StoreType})", operand.Type, mapping);
    }
}
