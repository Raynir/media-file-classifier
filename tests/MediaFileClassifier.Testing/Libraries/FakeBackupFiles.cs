using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

namespace MediaFileClassifier.Testing.Libraries;

/// <summary>
/// An <see cref="ILibraryBackupFiles"/> that writes no file: it records the calls and answers what the test set.
/// </summary>
public sealed class FakeBackupFiles : ILibraryBackupFiles
{
    /// <summary>
    /// Gets the options of each backup written.
    /// </summary>
    public List<LibraryBackupOptions> Written { get; } = [];

    /// <summary>
    /// Gets or sets what a write waits for.
    /// </summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>
    /// Gets or sets what a write fails with.
    /// </summary>
    public Exception? Failure { get; set; }

    /// <summary>
    /// Gets or sets what a listing answers.
    /// </summary>
    public IReadOnlyList<LibraryBackupFile>? Listed { get; set; }

    /// <summary>
    /// Gets what the last listing asked for.
    /// </summary>
    public (string Folder, Id<Library>? LibraryId) ListedFor { get; private set; }

    /// <inheritdoc />
    public async Task<LibraryBackupFile> WriteAsync(
        IOpenLibrary library,
        LibraryBackupOptions options,
        IProgress<LibraryBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Written.Add(options);
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return Failure is { } failure
            ? throw failure
            : new LibraryBackupFile("path", 1, new LibraryBackupInfo(1, library.Library.Id, "backup", DateTimeOffset.UnixEpoch, "1", 1, 0, 0, options.IsAutomatic, options.IncludeThumbnails));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<LibraryBackupFile>?> ListAsync(string folder, Id<Library>? libraryId = null, CancellationToken cancellationToken = default)
    {
        ListedFor = (folder, libraryId);
        return Task.FromResult(Listed);
    }

    /// <inheritdoc />
    public Task<LibraryBackupReading> ReadInfoAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task<LibraryBackupReading> CheckAsync(string path, IProgress<double>? progress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <inheritdoc />
    public Task<LibraryBackupReading> ExtractAsync(string path, string destinationDirectory, IProgress<double>? progress = null, Func<string, bool>? skip = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>
    /// Gets or sets what an estimate answers.
    /// </summary>
    public LibraryBackupEstimate Estimate { get; set; } = new(100, 20, 3);

    /// <summary>
    /// Gets the library last estimated.
    /// </summary>
    public IOpenLibrary? Estimated { get; private set; }

    /// <inheritdoc />
    public Task<LibraryBackupEstimate> EstimateAsync(IOpenLibrary library, CancellationToken cancellationToken = default)
    {
        Estimated = library;
        return Task.FromResult(Estimate);
    }

    /// <inheritdoc />
    public Task<long> MeasureAsync(string path, Func<string, bool>? skip = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
