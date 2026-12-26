using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Files for restore tests.
/// </summary>
internal static class RestoreTestFiles
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task DowngradeAsync(string database)
    {
        var connections = new LibraryConnectionFactory(database);
        await using (var db = await connections.CreateContextAsync(cancellationToken: Token))
        {
            var target = db.Database.GetMigrations().ElementAt(Library.CurrentSchemaVersion - 2);
            await db.GetService<IMigrator>().MigrateAsync(target, cancellationToken: Token);
        }

        connections.Close();
    }

    public static async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The tests' own SQL.
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>
    /// Overwrites the middle of the file, where a page or packed data is.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <returns>A task that completes when it's damaged.</returns>
    public static async Task DamageAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Write);
        stream.Position = stream.Length / 2;
        await stream.WriteAsync(Enumerable.Repeat((byte)0xA5, 8192).ToArray(), Token);
    }

    /// <summary>
    /// Makes a file that can't be restored.
    /// </summary>
    /// <param name="bed">The library.</param>
    /// <param name="kind">What is wrong with it.</param>
    /// <param name="backup">A sound <c>.mfcbackup</c> file.</param>
    /// <returns>Its path.</returns>
    public static async Task<string> MakeAsync(RestoreTestBed bed, string kind, string backup)
    {
        var path = bed.Temporary.Combine("made.file");
        switch (kind)
        {
            case "missing":
                return bed.Temporary.Combine("nothing.mfcbackup");
            case "text":
                await File.WriteAllTextAsync(path, new string('x', 500), Token);
                return path;
            case "this library":
                return bed.Layout.DatabasePath;
            case "other database":
                await ExecuteAsync(path, "CREATE TABLE a (b)");
                return path;
            case "package":
                await ExecuteAsync(path, $"PRAGMA application_id = {LibraryPackageFormat.ApplicationId}; CREATE TABLE a (b)");
                return path;
            case "cut mfcbackup":
                await File.WriteAllBytesAsync(path, (await File.ReadAllBytesAsync(backup, Token))[..5000], Token);
                return path;
            case "damaged mfcbackup":
                File.Copy(backup, path);
                await DamageAsync(path);
                return path;
            case "other library":
                await using (var other = await bed.Bed.Store.CreateAsync(bed.Temporary.Path, "Archive", Token))
                {
                    await other.Maintenance.BackupAsync(path, Token);
                }

                return path;
            case "in use":
                return backup;
            default:
                await bed.Session.Current!.Maintenance.BackupAsync(path, Token);
                if (kind == "newer db")
                {
                    await ExecuteAsync(path, $"INSERT INTO \"{LibraryDbContext.SchemaVersionTable}\" VALUES ('99990101000000_Future', '99.0')");
                }
                else
                {
                    await DamageAsync(path);
                }

                return path;
        }
    }
}
