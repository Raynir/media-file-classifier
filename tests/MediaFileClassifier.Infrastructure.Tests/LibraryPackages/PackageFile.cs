using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// Reads or changes a package file with plain SQL, for assertions and for breaking packages on purpose.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
internal static class PackageFile
{
    public static SqliteConnection Open(string path, bool write = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    public static long Count(string path, string table, string where = "1 = 1") =>
        Convert.ToInt64(Scalar(path, $"SELECT COUNT(*) FROM {table} WHERE {where}"), CultureInfo.InvariantCulture);

    public static object? Scalar(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public static List<object?[]> Rows(string path, string sql)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    public static void Execute(string path, string sql)
    {
        using var connection = Open(path, write: true);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Gets every text value in every table, with where it is, e.g. to look for paths.
    /// </summary>
    /// <param name="path">The package.</param>
    /// <returns>(table.column, text) pairs.</returns>
    public static List<(string Where, string Text)> AllText(string path)
    {
        var texts = new List<(string, string)>();
        using var connection = Open(path);
        var tables = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        foreach (var table in tables)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table}";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    if (!reader.IsDBNull(i) && reader.GetValue(i) is string text)
                    {
                        texts.Add(($"{table}.{reader.GetName(i)}", text));
                    }
                }
            }
        }

        return texts;
    }
}
