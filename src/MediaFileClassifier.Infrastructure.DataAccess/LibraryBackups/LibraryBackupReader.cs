using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// Reads library backups. .NET doesn't check the ZIP's own checksums, so the format has SHA-256 ones.
/// </summary>
internal static class LibraryBackupReader
{
    private const uint LocalHeaderSignature = 0x04034b50;
    private const uint EndOfDirectorySignature = 0x06054b50;
    private const int LocalHeaderLength = 30;
    private const int EndOfDirectoryLength = 22;
    private const int MaxInfoLength = 64 * 1024;
    private const int BufferSize = 1 << 20;
    private const int HashLength = 64;

    /// <summary>
    /// Reads the info part from the start of the file, and checks that the file has an end. A backup with thumbnails has
    /// hundreds of thousands of entries, and opening it as an archive would read all their names.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <returns>The reading.</returns>
    public static LibraryBackupReading ReadInfo(Stream stream)
    {
        stream.Position = 0;
        Span<byte> header = stackalloc byte[LocalHeaderLength];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalHeaderSignature)
        {
            return new LibraryBackupReading(LibraryBackupState.NotABackup, Problem: "The file isn't a ZIP archive.");
        }

        var method = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
        if (method != 0 || length is 0 or > MaxInfoLength || nameLength != LibraryBackupFormat.InfoEntry.Length)
        {
            return new LibraryBackupReading(LibraryBackupState.NotABackup, Problem: "The archive doesn't start with an info part.");
        }

        var rest = new byte[nameLength + extraLength + (int)length];
        var read = stream.ReadAtLeast(rest, rest.Length, throwOnEndOfStream: false);
        if (Encoding.ASCII.GetString(rest, 0, nameLength) != LibraryBackupFormat.InfoEntry)
        {
            return new LibraryBackupReading(LibraryBackupState.NotABackup, Problem: "The archive doesn't start with an info part.");
        }

        if (read < rest.Length)
        {
            return new LibraryBackupReading(LibraryBackupState.Damaged, Problem: "The file is cut short in the info part.");
        }

        var reading = LibraryBackupInfoJson.Parse(rest.AsSpan(nameLength + extraLength));
        return reading.State == LibraryBackupState.Ok && !HasEnd(stream)
            ? reading with { State = LibraryBackupState.Damaged, Problem = "The file is cut short." }
            : reading;
    }

    /// <summary>
    /// Reads every part and compares it with its checksum.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="open">Gives the stream to unpack an entry to, or <c>null</c> to only check it.</param>
    /// <param name="progress">Receives the part done.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reading.</returns>
    public static LibraryBackupReading ReadAll(Stream stream, Func<string, Stream?> open, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var reading = ReadInfo(stream);
        if (reading.State != LibraryBackupState.Ok)
        {
            return reading;
        }

        try
        {
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return FindProblem(archive, open, progress, cancellationToken) is { } problem
                ? reading with { State = LibraryBackupState.Damaged, Problem = problem }
                : reading;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return reading with { State = LibraryBackupState.Damaged, Problem = exception.Message };
        }
    }

    /// <summary>
    /// Makes the time of an entry. ZIP times have no time zone; this format writes them in UTC. They are kept because a
    /// thumbnail older than its picture is out of date.
    /// </summary>
    /// <param name="writtenAt">When the file was written, in UTC.</param>
    /// <returns>The time, in the years ZIP can hold.</returns>
    public static DateTimeOffset ToEntryTime(DateTime writtenAt) =>
        new(DateTime.SpecifyKind(writtenAt.Year is < 1980 or > 2107 ? new DateTime(1980, 1, 1) : writtenAt, DateTimeKind.Unspecified), TimeSpan.Zero);

    private static string? FindProblem(ZipArchive archive, Func<string, Stream?> open, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (archive.GetEntry(LibraryBackupFormat.ChecksumsEntry) is not { } checksumsEntry)
        {
            return "The checksums are missing.";
        }

        if (ReadChecksums(checksumsEntry) is not { } checksums)
        {
            return "The checksums can't be read.";
        }

        if (!checksums.ContainsKey(LibraryBackupFormat.InfoEntry) || !checksums.ContainsKey(LibraryLayout.DatabaseFileName))
        {
            return "The backup has no info part or no database.";
        }

        var percent = new PercentProgress(archive.Entries.Sum(entry => entry.Length), progress is null ? null : progress.Report);
        var buffer = new byte[BufferSize];
        foreach (var entry in archive.Entries)
        {
            if (entry == checksumsEntry)
            {
                continue;
            }

            // Removed as they are found, so what is left is missing, and an entry that comes twice is not known.
            if (!checksums.Remove(entry.FullName, out var expected))
            {
                return $"{entry.FullName} has no checksum.";
            }

            using var source = entry.Open();
            using var target = open(entry.FullName);
            if (Copy(source, target, buffer, percent, cancellationToken) != expected)
            {
                return $"{entry.FullName} is damaged.";
            }

            if (target is FileStream file)
            {
                file.Flush();
                File.SetLastWriteTimeUtc(file.SafeFileHandle, DateTime.SpecifyKind(entry.LastWriteTime.DateTime, DateTimeKind.Utc));
            }
        }

        return checksums.Count == 0 ? null : $"{checksums.Keys.First()} is missing.";
    }

    private static string Copy(Stream source, Stream? target, byte[] buffer, PercentProgress percent, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            target?.Write(buffer, 0, read);
            percent.Add(read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // One "<sha-256>  <name>" line per entry, as sha256sum writes.
    private static Dictionary<string, string>? ReadChecksums(ZipArchiveEntry entry)
    {
        var checksums = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < HashLength + 3
                || line[HashLength] != ' '
                || line[HashLength + 1] != ' '
                || !checksums.TryAdd(line[(HashLength + 2)..], line[..HashLength]))
            {
                return null;
            }
        }

        return checksums;
    }

    // The writer adds no archive comment, so the end record is the last 22 bytes.
    private static bool HasEnd(Stream stream)
    {
        if (stream.Length < LocalHeaderLength + EndOfDirectoryLength)
        {
            return false;
        }

        stream.Position = stream.Length - EndOfDirectoryLength;
        Span<byte> end = stackalloc byte[EndOfDirectoryLength];
        stream.ReadExactly(end);
        return BinaryPrimitives.ReadUInt32LittleEndian(end) == EndOfDirectorySignature;
    }
}
