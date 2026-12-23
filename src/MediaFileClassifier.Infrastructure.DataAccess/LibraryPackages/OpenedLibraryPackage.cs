using System.Globalization;
using System.Runtime.CompilerServices;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using Microsoft.Data.Sqlite;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// A validated package, read with short-lived read-only connections, so the file is open only while something reads.
/// An upgrade copy is deleted when the package is disposed and no read is open (SQLite's open file can't be deleted
/// on Windows), else when the last read ends.
/// </summary>
internal sealed class OpenedLibraryPackage : IOpenedLibraryPackage
{
    private readonly Action? release;
    private int disposed;
    private int activeReads;
    private int released;

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenedLibraryPackage"/> class.
    /// </summary>
    /// <param name="originalPath">The user's file.</param>
    /// <param name="readPath">The file to read: the user's file or an upgraded copy.</param>
    /// <param name="validation">The valid validation of <paramref name="readPath"/>.</param>
    /// <param name="sourceFormat">The format before any upgrade.</param>
    /// <param name="release">Deletes the upgraded copy; <see langword="null"/> when <paramref name="readPath"/> is the user's file.</param>
    public OpenedLibraryPackage(string originalPath, string readPath, LibraryPackageValidation validation, PackageFormatVersion sourceFormat, Action? release)
    {
        if (!validation.IsValid)
        {
            throw new ArgumentException("Only a valid package opens.", nameof(validation));
        }

        OriginalPath = originalPath;
        ReadPath = readPath;
        Validation = validation;
        Manifest = validation.Manifest!;
        SourceFormat = sourceFormat;
        this.release = release;
    }

    /// <inheritdoc />
    public string OriginalPath { get; }

    /// <inheritdoc />
    public string ReadPath { get; }

    /// <inheritdoc />
    public LibraryPackageManifest Manifest { get; }

    /// <inheritdoc />
    public LibraryPackageValidation Validation { get; }

    /// <inheritdoc />
    public PackageFormatVersion SourceFormat { get; }

    /// <inheritdoc />
    public bool WasUpgraded => release is not null;

    /// <inheritdoc />
    public bool IsNewerMinor =>
        SourceFormat.Major == LibraryPackageFormat.CurrentVersion.Major && SourceFormat.Minor > LibraryPackageFormat.CurrentVersion.Minor;

    /// <inheritdoc />
    public Task<LibraryPackageSummary> ReadSummaryAsync(CancellationToken cancellationToken = default) =>
        Task.Run(
            () =>
            {
                using var read = BeginRead();
                using var connection = Open();
                string name;
                Guid? activeModel;
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"SELECT name, active_search_model_id FROM {T.Library} LIMIT 1;";
                    using var reader = command.ExecuteReader();
                    if (!reader.Read())
                    {
                        throw new InvalidDataException("The package has no library row.");
                    }

                    name = reader.GetString(0);
                    activeModel = reader.IsDBNull(1) ? null : PackageEncoding.ReadGuid(reader.GetFieldValue<byte[]>(1));
                }

                cancellationToken.ThrowIfCancellationRequested();
                return new LibraryPackageSummary(
                    name,
                    activeModel,
                    Manifest.ItemCount,
                    (int)Count(connection, T.Folders),
                    (int)Count(connection, T.Collections),
                    (int)Count(connection, T.SavedSearches),
                    Count(connection, T.Embeddings))
                {
                    EmbeddingModels = ReadEmbeddingModels(connection),
                };
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<PackageFolder>> ReadFoldersAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<PackageFolder>>(
            () =>
            {
                using var read = BeginRead();
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT id, label FROM {T.Folders} ORDER BY label, id;";
                using var reader = command.ExecuteReader();
                var folders = new List<PackageFolder>();
                while (reader.Read())
                {
                    folders.Add(new PackageFolder(PackageEncoding.ReadGuid(reader.GetFieldValue<byte[]>(0)), reader.GetString(1)));
                }

                return folders;
            },
            cancellationToken);

    /// <inheritdoc />
    /// <remarks>SQLite reads synchronously: the connection opens on the thread pool, and every row is read on the thread
    /// that continues the enumeration, so enumerate off the UI thread.</remarks>
    public async IAsyncEnumerable<PackageItem> ReadItemsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var read = BeginRead();
        var (connection, command, reader) = await Task.Run(
            () =>
            {
                var connection = Open();
                var command = connection.CreateCommand();
                command.CommandText = $"""
                    SELECT id, folder_id, path, media_type, size_bytes, file_created_at, file_modified_at,
                           fingerprint, content_hash, perceptual_hash
                    FROM {T.Items}
                    ORDER BY id;
                    """;
                try
                {
                    return (connection, command, command.ExecuteReader());
                }
                catch
                {
                    command.Dispose();
                    connection.Dispose();
                    throw;
                }
            },
            cancellationToken).ConfigureAwait(false);
        using (connection)
        using (command)
        using (reader)
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new PackageItem(
                    PackageEncoding.ReadGuid(reader.GetFieldValue<byte[]>(0)),
                    PackageEncoding.ReadGuid(reader.GetFieldValue<byte[]>(1)),
                    reader.GetString(2),
                    PackageEncoding.ReadName<MediaType>(reader.GetString(3)),
                    reader.GetInt64(4),
                    PackageEncoding.ReadTime(reader.GetString(5)),
                    PackageEncoding.ReadTime(reader.GetString(6)),
                    new FileHashes
                    {
                        Fingerprint = PackageEncoding.ReadHash128(Bytes(reader, 7)),
                        ContentHash = PackageEncoding.ReadHash128(Bytes(reader, 8)),
                        PerceptualHash = PackageEncoding.ReadHash64(Bytes(reader, 9)),
                    });
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0 && Volatile.Read(ref activeReads) == 0)
        {
            ReleaseOnce();
        }

        return ValueTask.CompletedTask;
    }

    private static byte[]? Bytes(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<byte[]>(ordinal);

    private List<PackageEmbeddingModel> ReadEmbeddingModels(SqliteConnection connection)
    {
        var included = Manifest.EmbeddingModels.ToHashSet();
        var models = new List<PackageEmbeddingModel>();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, provider_id, model_name, version FROM {T.ModelRegistrations} ORDER BY model_name, version;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (included.Contains(PackageEncoding.ReadGuid(reader.GetFieldValue<byte[]>(0))))
            {
                models.Add(new PackageEmbeddingModel(reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        return models;
    }

    private static long Count(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // A table name constant of this assembly.
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
#pragma warning restore CA2100
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private ReadLease BeginRead()
    {
        Interlocked.Increment(ref activeReads);
        var lease = new ReadLease(this);
        if (Volatile.Read(ref disposed) != 0)
        {
            lease.Dispose();
            throw new ObjectDisposedException(GetType().FullName);
        }

        return lease;
    }

    private void EndRead()
    {
        if (Interlocked.Decrement(ref activeReads) == 0 && Volatile.Read(ref disposed) != 0)
        {
            ReleaseOnce();
        }
    }

    private void ReleaseOnce()
    {
        if (Interlocked.Exchange(ref released, 1) == 0)
        {
            release?.Invoke();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ReadPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false, // Don't keep the user's file open between reads.
        }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// One open read; disposing it ends the read.
    /// </summary>
    private sealed class ReadLease(OpenedLibraryPackage package) : IDisposable
    {
        private int ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref ended, 1) == 0)
            {
                package.EndRead();
            }
        }
    }
}
