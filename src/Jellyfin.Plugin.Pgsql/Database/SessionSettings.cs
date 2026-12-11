using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Npgsql;

namespace Jellyfin.Plugin.Pgsql.Database;

/// <summary>
/// The session settings every plugin connection runs with: time zone UTC and JIT compilation off.
/// </summary>
internal static partial class SessionSettings
{
    // Jellyfin's dates are UTC.
    private const string Utc = "UTC";

    // JIT-compiling Jellyfin's large queries costs seconds of CPU and hundreds of megabytes per backend.
    private const string JitOff = "-c jit=off";

    /// <summary>
    /// Parses a connection string and pins the session settings: <c>Timezone</c> is replaced with UTC and
    /// <c>-c jit=off</c> is appended to <c>Options</c> (or to <c>PGOPTIONS</c> when <c>Options</c> is unset).
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns>A new builder for the connection.</returns>
    /// <exception cref="ArgumentException">The connection string is not valid.</exception>
    public static NpgsqlConnectionStringBuilder Parse(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Timezone = Utc };

        // PostgreSQL applies -c switches in order, so the last one wins; Npgsql reads PGOPTIONS only when Options is unset.
        var configured = builder.Options ?? Environment.GetEnvironmentVariable("PGOPTIONS");
        builder.Options = string.IsNullOrWhiteSpace(configured) ? JitOff : configured.TrimEnd() + " " + JitOff;
        return builder;
    }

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

    /// <summary>
    /// Tells whether a connection string's <c>Options</c> (or <c>PGOPTIONS</c>) set <c>jit</c> to anything but off,
    /// which <see cref="Parse"/> overrides.
    /// </summary>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <returns><see langword="true"/> when a <c>jit</c> value other than off is set.</returns>
    /// <exception cref="ArgumentException">The connection string is not valid.</exception>
    public static bool IsJitTurnedOn(string connectionString)
    {
        var options = new NpgsqlConnectionStringBuilder(connectionString).Options ?? Environment.GetEnvironmentVariable("PGOPTIONS");
        return options is not null
            && OptionsJit().Matches(options).Any(match => !IsOff(match.Groups["value"].Value));
    }

    private static bool IsUtc(string zone)
        => string.IsNullOrWhiteSpace(zone)
            || string.Equals(zone, Utc, StringComparison.OrdinalIgnoreCase)
            || string.Equals(zone, "Etc/UTC", StringComparison.OrdinalIgnoreCase);

    // The usual false spellings PostgreSQL accepts for a boolean setting.
    private static bool IsOff(string value)
        => value.ToUpperInvariant() is "OFF" or "FALSE" or "NO" or "0" or "F" or "N";

    [GeneratedRegex(@"(?:-c\s*|--)timezone=(?<zone>[^\s'""]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptionsTimeZone();

    [GeneratedRegex(@"(?:-c\s*|--)jit=(?<value>[^\s'""]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptionsJit();
}
