using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Npgsql;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// Connection settings for sessions that evaluate date arithmetic in UTC, as Jellyfin's dates are UTC.
/// </summary>
internal static partial class UtcSession
{
    private const string Utc = "UTC";

    /// <summary>
    /// Parses a connection string and sets the session time zone to UTC, replacing any <c>Timezone</c> it sets.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>A new builder for the connection.</returns>
    /// <exception cref="ArgumentException">The connection string is not valid.</exception>
    public static NpgsqlConnectionStringBuilder Parse(string connectionString)
        => new(connectionString) { Timezone = Utc };

    /// <summary>
    /// Lists the time zones other than UTC that a connection string asks for, through <c>Timezone</c> or
    /// <c>-c TimeZone=…</c> in <c>Options</c>; <see cref="Parse"/> replaces all of them.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>The distinct non-UTC zone names, empty when there are none.</returns>
    /// <exception cref="ArgumentException">The connection string is not valid.</exception>
    public static IReadOnlyList<string> FindReplacedTimeZones(string connectionString)
    {
        var configured = new NpgsqlConnectionStringBuilder(connectionString);
        var fromOptions = configured.Options is null
            ? []
            : OptionsTimeZone().Matches(configured.Options).Select(match => match.Groups["zone"].Value);
        return new[] { configured.Timezone }
            .Concat(fromOptions)
            .OfType<string>()
            .Where(zone => !IsUtc(zone))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsUtc(string zone)
        => string.IsNullOrWhiteSpace(zone)
            || string.Equals(zone, Utc, StringComparison.OrdinalIgnoreCase)
            || string.Equals(zone, "Etc/UTC", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"(?:-c\s*|--)timezone=(?<zone>[^\s'""]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptionsTimeZone();
}
