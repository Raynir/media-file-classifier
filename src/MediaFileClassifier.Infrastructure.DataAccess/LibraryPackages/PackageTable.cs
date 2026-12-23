using System.Globalization;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// One prepared <c>INSERT</c> into a package table, reused for every row.
/// </summary>
internal sealed class PackageTable : IDisposable
{
    private readonly SqliteCommand command;
    private readonly SqliteParameter[] parameters;

    /// <summary>
    /// Initializes a new instance of the <see cref="PackageTable"/> class.
    /// </summary>
    /// <param name="connection">The package connection.</param>
    /// <param name="transaction">The package's transaction.</param>
    /// <param name="table">The table.</param>
    /// <param name="columns">The columns, in the order <see cref="Insert"/> takes the values.</param>
    public PackageTable(SqliteConnection connection, SqliteTransaction transaction, string table, params string[] columns)
    {
        command = connection.CreateCommand();
        command.Transaction = transaction;
        var names = columns.Select((_, i) => string.Create(CultureInfo.InvariantCulture, $"$p{i}")).ToArray();
#pragma warning disable CA2100 // Table and column names are constants of this assembly; values are parameters.
        command.CommandText = $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", names)})";
#pragma warning restore CA2100
        parameters = [.. names.Select(name => command.Parameters.Add(new SqliteParameter { ParameterName = name }))];
    }

    /// <summary>
    /// Gets the number of rows inserted.
    /// </summary>
    public long Count { get; private set; }

    /// <summary>
    /// Inserts one row.
    /// </summary>
    /// <param name="values">The values, one per column; <see langword="null"/> is SQL NULL.</param>
    public void Insert(params object?[] values)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            parameters[i].Value = values[i] ?? DBNull.Value;
        }

        command.ExecuteNonQuery();
        Count++;
    }

    /// <inheritdoc />
    public void Dispose() => command.Dispose();
}
