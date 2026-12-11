using System;

namespace Jellyfin.Server.Migrations;

/// <summary>
/// Stands in for the attribute that marks Jellyfin's code migrations; the catalog matches it by full name.
/// </summary>
/// <param name="order">The migration order, as Jellyfin writes it.</param>
/// <param name="name">The migration name.</param>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class JellyfinMigrationAttribute(string order, string name) : Attribute
{
    public string Order { get; } = order;

    public string Name { get; } = name;
}
