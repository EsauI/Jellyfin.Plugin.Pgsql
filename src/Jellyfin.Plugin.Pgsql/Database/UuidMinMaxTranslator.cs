using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// Translates <c>Min</c> and <c>Max</c> over a <c>uuid</c> to <c>min(x::text COLLATE "C")::uuid</c>; PostgreSQL has no uuid aggregates
/// and SQLite, which stores ids as uppercase hex text, compares them as text.
/// </summary>
internal sealed class UuidMinMaxTranslator : IAggregateMethodCallTranslator
{
    private const string UuidStoreType = "uuid";

    // Byte-wise "C" order of the lowercase hex text is uuid order and SQLite's BINARY order of its uppercase text.
    private const string BinaryCollation = "C";

    private readonly NpgsqlSqlExpressionFactory _sqlExpressionFactory;
    private readonly RelationalTypeMapping _textMapping;

    public UuidMinMaxTranslator(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
    {
        _sqlExpressionFactory = sqlExpressionFactory as NpgsqlSqlExpressionFactory
            ?? throw new InvalidOperationException("The PostgreSQL provider's SQL expression factory is required to translate uuid aggregates.");
        _textMapping = typeMappingSource.FindMapping(typeof(string))
            ?? throw new InvalidOperationException("The PostgreSQL provider has no mapping for text.");
    }

    /// <inheritdoc/>
    public SqlExpression? Translate(
        MethodInfo method,
        EnumerableExpression source,
        IReadOnlyList<SqlExpression> arguments,
        IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(source);

        if (source.Selector is not SqlExpression { TypeMapping.StoreType: UuidStoreType } selector)
        {
            return null;
        }

        var function = AggregateName(method);
        if (function is null)
        {
            return null;
        }

        // Npgsql's own min/max goes through AggregateFunction too, which renders the group's Where as FILTER and Distinct.
        var text = new CollateExpression(_sqlExpressionFactory.Convert(selector, typeof(string), _textMapping), BinaryCollation);
        SqlExpression aggregate = _sqlExpressionFactory.AggregateFunction(
            function,
            [text],
            source,
            nullable: true,
            argumentsPropagateNullability: [false],
            typeof(string),
            _textMapping);
        return _sqlExpressionFactory.Convert(aggregate, selector.Type, selector.TypeMapping);
    }

    private static string? AggregateName(MethodInfo method)
    {
        if (method.DeclaringType != typeof(Queryable))
        {
            return null;
        }

        var definition = method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;
        if (definition == QueryableMethods.MinWithoutSelector || definition == QueryableMethods.MinWithSelector)
        {
            return "min";
        }

        if (definition == QueryableMethods.MaxWithoutSelector || definition == QueryableMethods.MaxWithSelector)
        {
            return "max";
        }

        return null;
    }
}
