using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Pgsql.Database;
using Jellyfin.Plugin.Pgsql.Tests.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Jellyfin.Plugin.Pgsql.Tests.SqliteImport;

/// <summary>
/// A SQLite database with the Jellyfin 12.4 schema and generated rows of every column type in every table.
/// </summary>
internal sealed class SqliteFixture : IDisposable
{
    public const int RowsPerTable = 3;

    private readonly Dictionary<string, List<Dictionary<string, object?>>> _rows = new(StringComparer.Ordinal);

    private SqliteFixture(string directory)
    {
        Directory = directory;
        Path = System.IO.Path.Combine(directory, "jellyfin.db");
    }

    public string Directory { get; }

    public string Path { get; }

    /// <summary>
    /// Creates the database with the Jellyfin 12.4 schema, the given EF migration ids and the code migrations of a fresh 12.4 install.
    /// </summary>
    /// <param name="efMigrationIds">The EF migration ids to record; defaults to the ones up to the supported schema version.</param>
    /// <param name="seed">Whether to generate rows in every table.</param>
    /// <returns>The fixture.</returns>
    public static SqliteFixture Create(IEnumerable<string>? efMigrationIds = null, bool seed = true)
    {
#pragma warning disable CA2000 // Disposed on the failure path; the caller owns it otherwise.
        var fixture = new SqliteFixture(System.IO.Directory.CreateTempSubdirectory("jf-sqlite-fixture-").FullName);
#pragma warning restore CA2000
        try
        {
            using var connection = fixture.Open(readOnly: false);
            Execute(connection, ReadSchema());

            foreach (var id in efMigrationIds ?? FixtureCatalog.EfIds.Where(id => id != FixtureCatalog.FutureMigration))
            {
                Execute(connection, "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ($id, '10.0.11')", ("$id", id));
            }

            foreach (var id in Jellyfin124CodeMigrations.SeededIds)
            {
                Execute(connection, "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ($id, '12.4.0')", ("$id", id));
            }

            if (seed)
            {
                fixture.Seed(connection);
            }

            return fixture;
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    public static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public static SqliteConnection OpenFile(string path, bool readOnly)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,

            // Rows are inserted with forward references and, where a test needs them, orphans, as older databases hold.
            ForeignKeys = false,
        }.ConnectionString);
        connection.Open();
        return connection;
    }

    public SqliteConnection Open(bool readOnly)
        => OpenFile(Path, readOnly);

    public void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open(readOnly: false);
        Execute(connection, sql, parameters);
    }

    public IReadOnlyList<string> Tables() => _rows.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        System.IO.Directory.Delete(Directory, recursive: true);
    }

    private static string ReadSchema()
    {
        using var stream = typeof(SqliteFixture).Assembly.GetManifestResourceStream("jellyfin-12.4-sqlite-schema.sql")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The statements come from the fixture itself.
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        command.ExecuteNonQuery();
    }

    private static string Text(Guid value) => value.ToString("D", CultureInfo.InvariantCulture).ToUpperInvariant();

    private static Guid GuidFor(string table, int row, string column)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(table + "/" + column + "/" + row.ToString(CultureInfo.InvariantCulture)));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static List<IEntityType> Order(List<IEntityType> entities)
    {
        var ordered = new List<IEntityType>();
        var visiting = new HashSet<IEntityType>();
        void Visit(IEntityType entity)
        {
            if (ordered.Contains(entity) || !visiting.Add(entity))
            {
                return;
            }

            foreach (var key in entity.GetForeignKeys().Where(key => key.PrincipalEntityType != entity))
            {
                Visit(key.PrincipalEntityType);
            }

            ordered.Add(entity);
        }

        entities.ForEach(Visit);
        return ordered;
    }

    private static object ValueFor(string table, IProperty property, int row)
    {
        var column = property.GetColumnName();
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (type == typeof(Guid))
        {
            return Text(GuidFor(table, row, column));
        }

        if (type == typeof(DateTime))
        {
            return new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddDays(row).AddTicks(1234567 + row).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
        }

        if (type == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero).AddDays(row).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
        }

        if (type == typeof(bool))
        {
            return row % 2 == 0 ? 1L : 0L;
        }

        if (type.IsEnum)
        {
            return (long)(row % 2);
        }

        if (type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
        {
            return (long)(row + 1);
        }

        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
        {
            return row + 0.5;
        }

        if (type == typeof(string))
        {
            return "v" + row.ToString(CultureInfo.InvariantCulture);
        }

        if (type == typeof(byte[]))
        {
            return new byte[] { (byte)row, 0, 255, 16 };
        }

        if (type.IsGenericType && type.GetGenericArguments()[0] == typeof(long))
        {
            return "[0," + (100 * (row + 1)).ToString(CultureInfo.InvariantCulture) + ",9223372036854775807]";
        }

        throw new NotSupportedException($"The fixture cannot generate {table}.{column} of type {property.ClrType}.");
    }

    private void Seed(SqliteConnection connection)
    {
        using var context = new PostgreSqlDesignTimeDbContextFactory().CreateDbContext([]);
        var tables = context.Model.GetEntityTypes().Where(entity => entity.GetTableName() is not null).ToList();
        foreach (var entity in Order(tables))
        {
            Generate(connection, entity);
        }
    }

    private void Generate(SqliteConnection connection, IEntityType entity)
    {
        var table = entity.GetTableName()!;
        var rows = new List<Dictionary<string, object?>>();
        var foreignKeys = entity.GetForeignKeys().ToList();
        for (var i = 0; i < RowsPerTable; i++)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in entity.GetProperties().Where(property => property.GetColumnName() is not null))
            {
                var key = foreignKeys.FirstOrDefault(foreign => foreign.Properties.Contains(property));
                if (key is not null)
                {
                    values[property.GetColumnName()] = ForeignValue(table, key, property, i);
                }
                else if (property.IsNullable && i % 2 == 1)
                {
                    values[property.GetColumnName()] = null;
                }
                else
                {
                    values[property.GetColumnName()] = ValueFor(table, property, i);
                }
            }

            rows.Add(values);
        }

        if (table == "BaseItems")
        {
            // A parent defined earlier, and a forward reference: the first row points at a row that is inserted after it.
            rows[1]["ParentId"] = rows[0]["Id"];
            rows[0]["OwnerId"] = rows[2]["Id"];
        }

        foreach (var row in rows)
        {
            var columns = row.Keys.ToList();
            Execute(
                connection,
                $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => "\"" + c + "\""))}) VALUES ({string.Join(", ", columns.Select((_, n) => "$p" + n.ToString(CultureInfo.InvariantCulture)))})",
                columns.Select((column, n) => ("$p" + n.ToString(CultureInfo.InvariantCulture), row[column])).ToArray());
        }

        _rows[table] = rows;
    }

    private object? ForeignValue(string table, IForeignKey key, IProperty property, int row)
    {
        var principalTable = key.PrincipalEntityType.GetTableName()!;
        var principalProperty = key.PrincipalKey.Properties[key.Properties.ToList().IndexOf(property)];
        if (principalTable == table)
        {
            // Self references are set explicitly where a test needs one.
            return null;
        }

        var parents = _rows[principalTable];
        return parents[row % parents.Count][principalProperty.GetColumnName()];
    }
}
