using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Writing a backup: the database is copied next to the backup, packed with the pictures, checked, and the result renamed.
/// </summary>
internal sealed partial class LibraryBackupFiles
{
    private static string AppVersion()
    {
        var version = typeof(LibraryBackupFiles).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }

    private async Task<LibraryBackupFile> WriteCoreAsync(
        IOpenLibrary library,
        LibraryBackupOptions options,
        IProgress<LibraryBackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var folder = Path.GetFullPath(options.Folder);
        var names = LibraryBackupNames.PartialNames(library.Library.Id);
        var partialPath = Path.Combine(folder, names.Backup);
        var databasePath = Path.Combine(folder, names.Database);
        try
        {
            Directory.CreateDirectory(folder);
            RemoveLeftovers(folder, library.Library.Id);
            var createdAt = timeProvider.GetLocalNow();
            var info = await WritePartialAsync(library, options, createdAt, partialPath, databasePath, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var path = MoveToFreeName(partialPath, folder, info);
            var size = new FileInfo(path).Length;
            LogWritten(library.Layout.RootDirectory, path, info.ItemCount, size);
            return new LibraryBackupFile(path, size, info);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failure = exception is LibraryBackupException known && (known.Problem != LibraryBackupProblem.CheckFailed || Directory.Exists(folder))
                ? known
                : new LibraryBackupException(FindProblem(exception, folder), exception.Message, exception);
            LogFailed(failure, library.Layout.RootDirectory, folder, failure.Problem);
            throw failure;
        }
        finally
        {
            RemoveTemporary(partialPath);
            RemoveTemporary(databasePath);
            RemoveTemporary(databasePath + "-journal");
        }
    }

    private async Task<LibraryBackupInfo> WritePartialAsync(
        IOpenLibrary library,
        LibraryBackupOptions options,
        DateTimeOffset createdAt,
        string partialPath,
        string databasePath,
        IProgress<LibraryBackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        // Held open from the start to the check, so another app instance sees that the temporary files are in use.
        await using var output = new FileStream(partialPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize);
        progress?.Report(new LibraryBackupProgress(LibraryBackupStage.CopyingDatabase, null));

        using var pictures = new OpenPictures(this);
        var thumbnails = options.IncludeThumbnails ? FindThumbnails(library.Layout, cancellationToken) : [];
        var thumbnailBytes = thumbnails.Sum(thumbnail => thumbnail.Length);
        var space = await library.Maintenance.GetSpaceAsync(cancellationToken).ConfigureAwait(false);

        // A picture the user replaces while the database is copied is deleted, but the copy still names it. An open file
        // stays readable, so the pictures are opened right before the copy, and those added meanwhile after it.
        pictures.Open(library.Layout);
        CheckSpace(Path.GetDirectoryName(partialPath)!, ((space.FileBytes - space.FreeBytes) * 2) + pictures.Bytes + thumbnailBytes);

        var copyProgress = progress is null
            ? null
            : new DirectProgress(part => progress.Report(new LibraryBackupProgress(LibraryBackupStage.CopyingDatabase, part)));
        await library.Maintenance.BackupAsync(databasePath, copyProgress, cancellationToken).ConfigureAwait(false);
        foreach (var jobType in options.LeaveOutUnfinishedJobs)
        {
            await store.RemoveUnfinishedJobsAsync(databasePath, jobType, cancellationToken).ConfigureAwait(false);
        }

        pictures.Open(library.Layout);
        var info = await ReadInfoAsync(library.Library.Id, options, createdAt, databasePath, cancellationToken).ConfigureAwait(false);
        var infoPart = LibraryBackupInfoJson.Serialize(info);
        var total = infoPart.Length + info.DatabaseBytes + pictures.Bytes + thumbnailBytes;
        var percent = new PercentProgress(
            total,
            progress is null ? null : part => progress.Report(new LibraryBackupProgress(LibraryBackupStage.Packing, part)));
        percent.Add(0);
        Pack(output, infoPart, databasePath, pictures, thumbnails, percent, cancellationToken);

        progress?.Report(new LibraryBackupProgress(LibraryBackupStage.Checking, null));
        await CheckWrittenAsync(output, databasePath, cancellationToken).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
        return info;
    }

    // The database is checked as the copy that was packed, and the packed parts by the checksums made while packing.
    private async Task CheckWrittenAsync(FileStream output, string databasePath, CancellationToken cancellationToken)
    {
        var integrity = await store.CheckBackupAsync(databasePath, cancellationToken).ConfigureAwait(false);
        if (!integrity.IsOk)
        {
            throw new LibraryBackupException(LibraryBackupProblem.CheckFailed, "The database copy is damaged: " + string.Join("; ", integrity.Problems.Take(5)));
        }

        var reading = LibraryBackupReader.ReadAll(output, _ => null, progress: null, cancellationToken);
        if (reading.State != LibraryBackupState.Ok)
        {
            throw new LibraryBackupException(LibraryBackupProblem.CheckFailed, $"The backup is {reading.State}: {reading.Problem}");
        }
    }

    private void Pack(
        FileStream output,
        byte[] infoPart,
        string databasePath,
        OpenPictures pictures,
        List<BackupPart> thumbnails,
        PercentProgress percent,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var checksums = new StringBuilder();
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        using (var json = new MemoryStream(infoPart))
        {
            AddEntry(LibraryBackupFormat.InfoEntry, json, DateTime.UtcNow);
        }

        using (var database = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0))
        {
            AddEntry(LibraryLayout.DatabaseFileName, database, DateTime.UtcNow);
        }

        foreach (var (entry, stream) in pictures.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddPicture(entry, stream.Name, stream.Length, () => stream);
        }

        foreach (var thumbnail in thumbnails)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddPicture(
                thumbnail.Entry,
                thumbnail.Path,
                thumbnail.Length,
                () => new FileStream(thumbnail.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0));
        }

        // Last and without a line of its own: a file without it isn't complete.
        using var target = archive.CreateEntry(LibraryBackupFormat.ChecksumsEntry, CompressionLevel.NoCompression).Open();
        using var writer = new StreamWriter(target, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(checksums);

        void AddPicture(string name, string path, long length, Func<FileStream> open)
        {
            if (ReadPicture(path, open) is not var (content, writtenAt))
            {
                percent.Add(length);
                return;
            }

            using (content)
            {
                AddEntry(name, content, writtenAt);
            }
        }

        void AddEntry(string name, Stream source, DateTime writtenAt)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var added = archive.CreateEntry(name, CompressionLevel.NoCompression);
            added.LastWriteTime = LibraryBackupReader.ToEntryTime(writtenAt);
            using (var entry = added.Open())
            {
                int read;
                while ((read = source.Read(buffer)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    entry.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                    percent.Add(read);
                }
            }

            checksums.Append(Convert.ToHexStringLower(hash.GetHashAndReset())).Append("  ").Append(name).Append('\n');
        }
    }

    // Read whole before its entry is started, so one that can't be read is left out and doesn't stop the backup of
    // everything else, and closed at once, so the app can replace the file.
    private (MemoryStream Content, DateTime WrittenAt)? ReadPicture(string path, Func<FileStream> open)
    {
        try
        {
            using var file = open();
            var content = new MemoryStream((int)Math.Min(file.Length, Array.MaxLength));
            file.CopyTo(content);
            content.Position = 0;
            return (content, File.GetLastWriteTimeUtc(file.SafeFileHandle));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogPictureSkipped(exception, path);
            return null;
        }
    }

    private List<BackupPart> FindThumbnails(LibraryLayout layout, CancellationToken cancellationToken)
    {
        var parts = new List<BackupPart>();
        foreach (var shard in ListFolder(layout.ThumbnailsDirectory, folder => folder.EnumerateDirectories().Where(shard => LibraryFiles.IsThumbnailShard(shard.Name))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            parts.AddRange(ListFolder(
                shard.FullName,
                folder => folder.EnumerateFiles()
                    .Where(file => LibraryBackupNames.IsThumbnail(file.Name))
                    .Select(file => new BackupPart($"{LibraryLayout.ThumbnailsFolderName}/{shard.Name}/{file.Name}", file.FullName, file.Length))));
        }

        return parts;
    }

    // A picture folder of the library that can't be read is left out like a picture, and isn't mistaken for a problem with
    // the backup folder.
    private List<T> ListFolder<T>(string path, Func<DirectoryInfo, IEnumerable<T>> list)
    {
        try
        {
            return [.. list(new DirectoryInfo(path))];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogPictureSkipped(exception, path);
            return [];
        }
    }

    private void CheckSpace(string folder, long neededBytes)
    {
        // A drive connected as a folder has its own free space, which .NET doesn't tell: there the writing itself finds out.
        if (FreeSpace(folder) is { } free && free < neededBytes && !IsBehindLink(folder))
        {
            throw new LibraryBackupException(LibraryBackupProblem.NoSpace, $"The backup needs {neededBytes} bytes, and {free} are free.")
            {
                MissingBytes = neededBytes - free,
            };
        }
    }

    private static bool IsBehindLink(string folder)
    {
        for (var directory = new DirectoryInfo(folder); directory?.Parent is not null; directory = directory.Parent)
        {
            if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }

        return false;
    }

    // From the copy, not the open library, so the info part describes what the backup holds.
    private static async Task<LibraryBackupInfo> ReadInfoAsync(
        Id<Library> libraryId,
        LibraryBackupOptions options,
        DateTimeOffset createdAt,
        string databasePath,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT "name", "schema_version", (SELECT count(*) FROM "media_item" i WHERE "status" <> $excluded
                AND NOT EXISTS (SELECT 1 FROM "item_pair" p WHERE p."item_id" = i."id")) FROM "library"
            """;
        command.Parameters.AddWithValue("$excluded", (int)MediaItemStatus.Excluded);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new LibraryBackupInfo(
            LibraryBackupFormat.Version,
            libraryId,
            reader.GetString(0),
            createdAt,
            AppVersion(),
            reader.GetInt32(1),
            reader.GetInt32(2),
            new FileInfo(databasePath).Length,
            options.IsAutomatic,
            options.IncludeThumbnails);
    }

    private static string MoveToFreeName(string partialPath, string folder, LibraryBackupInfo info)
    {
        for (var attempt = 1; ; attempt++)
        {
            var path = Path.Combine(folder, LibraryBackupNames.FileName(info.LibraryName, info.CreatedAt, info.IsAutomatic, attempt));
            if (Path.Exists(path))
            {
                continue;
            }

            try
            {
                File.Move(partialPath, path);
                return path;
            }
            catch (IOException) when (Path.Exists(path) && File.Exists(partialPath))
            {
                // Another program took the name in between.
            }
        }
    }

    private LibraryBackupProblem FindProblem(Exception exception, string folder)
    {
        var problem = store.GetWriteProblem(exception);
        if (problem == LibraryWriteProblem.NoSpace)
        {
            return LibraryBackupProblem.NoSpace;
        }

        // A drive that was removed fails in many ways, depending on the step and the kind of drive.
        if (!Directory.Exists(folder))
        {
            return LibraryBackupProblem.FolderNotFound;
        }

        return exception is SqliteException sqlite && SqliteBackup.IsDamaged(sqlite) ? LibraryBackupProblem.CheckFailed
            : problem == LibraryWriteProblem.NotWritable ? LibraryBackupProblem.NotWritable
            : LibraryBackupProblem.Other;
    }

    // What a killed backup of this library left. The unfinished backup goes first: while another instance writes it (a copy
    // of the library folder has the same ID), it can't be deleted, and then its database copy stays too.
    private void RemoveLeftovers(string folder, Id<Library> libraryId)
    {
        var leftovers = Directory.EnumerateFiles(folder, "mfcbackup-*")
            .Select(path => (Path: path, Stem: LibraryBackupNames.PartialStem(Path.GetFileName(path), libraryId)))
            .Where(file => file.Stem is not null)
            .GroupBy(file => file.Stem, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var group in leftovers)
        {
            if (RemoveTemporary(Path.Combine(folder, group.Key + ".partial")))
            {
                foreach (var file in group)
                {
                    RemoveTemporary(file.Path);
                }
            }
        }
    }

    private bool RemoveTemporary(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            // The drive or the folder is gone, or was never there.
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogNotRemoved(exception, path);
            return false;
        }
    }

    private sealed record BackupPart(string Entry, string Path, long Length);

    // Progress<T> would post to a synchronization context and could report out of order.
    private sealed class DirectProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>
    /// The covers and search pictures of a library, held open.
    /// </summary>
    private sealed class OpenPictures(LibraryBackupFiles owner) : IDisposable
    {
        private readonly Dictionary<string, FileStream> files = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<KeyValuePair<string, FileStream>> Files => files;

        public long Bytes => files.Values.Sum(file => file.Length);

        public void Open(LibraryLayout layout)
        {
            Open(layout.CoversDirectory, LibraryLayout.CoversFolderName);
            Open(layout.SearchImagesDirectory, LibraryLayout.SearchImagesFolderName);
        }

        public void Dispose()
        {
            foreach (var file in files.Values)
            {
                file.Dispose();
            }
        }

        private void Open(string directory, string folderName)
        {
            foreach (var file in owner.ListFolder(directory, folder => folder.EnumerateFiles().Where(file => LibraryBackupNames.IsPicture(file.Name))))
            {
                var path = file.FullName;
                var entry = $"{folderName}/{file.Name}";
                if (files.ContainsKey(entry))
                {
                    continue;
                }

                try
                {
                    files.Add(entry, new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // One picture that can't be read doesn't stop the backup of everything else.
                    owner.LogPictureSkipped(exception, path);
                }
            }
        }
    }
}
