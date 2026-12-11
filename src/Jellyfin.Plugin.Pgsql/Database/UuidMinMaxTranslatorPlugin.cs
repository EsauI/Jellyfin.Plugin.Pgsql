using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// Plugs <see cref="UuidMinMaxTranslator"/> into EF Core's aggregate translation.
/// </summary>
/// <param name="sqlExpressionFactory">The provider's expression factory.</param>
/// <param name="typeMappingSource">The provider's type mappings.</param>
internal sealed class UuidMinMaxTranslatorPlugin(ISqlExpressionFactory sqlExpressionFactory, IRelationalTypeMappingSource typeMappingSource)
    : IAggregateMethodCallTranslatorPlugin
{
    /// <inheritdoc/>
    public IEnumerable<IAggregateMethodCallTranslator> Translators { get; } = [new UuidMinMaxTranslator(sqlExpressionFactory, typeMappingSource)];
}
