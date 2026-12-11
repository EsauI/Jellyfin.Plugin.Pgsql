using System;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;
using NpgsqlTypes;

namespace Jellyfin.Plugin.Pgsql.SqliteImport;

/// <summary>
/// Converts a value as SQLite stored it to the type of a PostgreSQL column and writes it into a binary COPY.
/// </summary>
internal static class SqliteValueWriter
{
    /// <summary>
    /// Whether a PostgreSQL type can be filled from SQLite by <see cref="WriteAsync"/>.
    /// </summary>
    /// <param name="typeName">The PostgreSQL type.</param>
    /// <returns><see langword="true"/> when the type is supported.</returns>
    public static bool Supports(string typeName) => typeName is "uuid" or "boolean" or "timestamp with time zone" or "bytea"
        or "text" or "character varying" or "integer" or "bigint" or "smallint" or "real" or "double precision" or "bigint[]";

    /// <summary>
    /// Describes a value for an error message, without echoing a long value in full.
    /// </summary>
    /// <param name="raw">The value read from SQLite.</param>
    /// <returns>A short description.</returns>
    public static string Preview(object? raw)
        => raw is byte[] bytes ? $"a blob of {bytes.Length} bytes" : $"'{Truncate(Convert.ToString(raw, CultureInfo.InvariantCulture))}'";

    /// <summary>
    /// Writes one value.
    /// </summary>
    /// <param name="importer">The COPY in progress; the row has been started.</param>
    /// <param name="typeName">The PostgreSQL type of the column.</param>
    /// <param name="raw">The value read from SQLite: <see langword="null"/>, long, double, string or byte[].</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes when the value is written.</returns>
    /// <exception cref="FormatException">The value does not fit the column type.</exception>
    public static async ValueTask WriteAsync(NpgsqlBinaryImporter importer, string typeName, object? raw, CancellationToken cancellationToken)
    {
        if (raw is null)
        {
            await importer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (typeName)
        {
            case "uuid":
                await importer.WriteAsync(ToGuid(raw), NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                break;
            case "boolean":
                await importer.WriteAsync(ToBoolean(raw), NpgsqlDbType.Boolean, cancellationToken).ConfigureAwait(false);
                break;
            case "timestamp with time zone":
                await importer.WriteAsync(ToUtc(raw), NpgsqlDbType.TimestampTz, cancellationToken).ConfigureAwait(false);
                break;
            case "bytea":
                await importer.WriteAsync(raw as byte[] ?? throw Unexpected(raw, "a blob"), NpgsqlDbType.Bytea, cancellationToken).ConfigureAwait(false);
                break;
            case "text":
                await importer.WriteAsync(ToText(raw), NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                break;
            case "character varying":
                await importer.WriteAsync(ToText(raw), NpgsqlDbType.Varchar, cancellationToken).ConfigureAwait(false);
                break;
            case "integer":
                await importer.WriteAsync(checked((int)ToInt64(raw)), NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                break;
            case "smallint":
                await importer.WriteAsync(checked((short)ToInt64(raw)), NpgsqlDbType.Smallint, cancellationToken).ConfigureAwait(false);
                break;
            case "bigint":
                await importer.WriteAsync(ToInt64(raw), NpgsqlDbType.Bigint, cancellationToken).ConfigureAwait(false);
                break;
            case "real":
                await importer.WriteAsync((float)ToDouble(raw), NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
                break;
            case "double precision":
                await importer.WriteAsync(ToDouble(raw), NpgsqlDbType.Double, cancellationToken).ConfigureAwait(false);
                break;
            case "bigint[]":
                await importer.WriteAsync(ToInt64Array(raw), NpgsqlDbType.Array | NpgsqlDbType.Bigint, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException($"The PostgreSQL column type '{typeName}' is not supported by the SQLite import.");
        }
    }

    private static Guid ToGuid(object raw) => raw switch
    {
        string text => Guid.Parse(text, CultureInfo.InvariantCulture),
        byte[] { Length: 16 } bytes => new Guid(bytes),
        _ => throw Unexpected(raw, "a GUID"),
    };

    private static bool ToBoolean(object raw) => raw switch
    {
        long number => number != 0,
        string text => bool.Parse(text),
        _ => throw Unexpected(raw, "a boolean"),
    };

    private static DateTime ToUtc(object raw) => raw is string text
        ? DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
        : throw Unexpected(raw, "a date and time");

    private static string ToText(object raw) => raw switch
    {
        string text => text,
        long number => number.ToString(CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        _ => throw Unexpected(raw, "text"),
    };

    private static long ToInt64(object raw) => raw switch
    {
        long number => number,
        string text => long.Parse(text, CultureInfo.InvariantCulture),
        _ => throw Unexpected(raw, "an integer"),
    };

    private static double ToDouble(object raw) => raw switch
    {
        double number => number,
        long number => number,
        string text => double.Parse(text, CultureInfo.InvariantCulture),
        _ => throw Unexpected(raw, "a number"),
    };

    private static long[] ToInt64Array(object raw) => raw is string json
        ? JsonSerializer.Deserialize<long[]>(json) ?? throw Unexpected(raw, "a list of numbers")
        : throw Unexpected(raw, "a list of numbers");

    private static FormatException Unexpected(object raw, string expected)
        => new($"{Preview(raw)} is not {expected}.");

    private static string Truncate(string? value) => value is { Length: > 48 } ? value[..48] + "..." : value ?? string.Empty;
}
