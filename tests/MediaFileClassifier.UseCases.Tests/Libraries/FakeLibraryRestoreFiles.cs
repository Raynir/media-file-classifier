using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// Restore files of a library that nothing was restored in. What the clean-up does is up to the test.
/// </summary>
internal sealed class FakeLibraryRestoreFiles : ILibraryRestoreFiles
{
    public Func<LibraryLayout, CancellationToken, Task> OnDeleteExpired { get; set; } = (_, _) => Task.CompletedTask;

    public Func<LibraryLayout, Task> OnDeleteUnfinished { get; set; } = _ => Task.CompletedTask;

    public Task DeleteExpiredAsync(LibraryLayout library, TimeSpan period, CancellationToken cancellationToken = default) =>
        OnDeleteExpired(library, cancellationToken);

    public Task DeleteUnfinishedAsync(LibraryLayout library) => OnDeleteUnfinished(library);

    public IReadOnlyList<KeptLibraryData> GetKept(LibraryLayout library) => [];

    public string FindDatabase(LibraryLayout library) => library.DatabasePath;

    public Task<RestoreSource> IdentifyAsync(string path, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<RestoreSource> InspectAsync(string path, LibraryLayout? library, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<PreparedRestore> PrepareAsync(
        string path,
        LibraryLayout library,
        Id<Library> libraryId,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<KeptLibraryData> ReplaceAsync(PreparedRestore prepared) => throw new NotSupportedException();

    public Task<KeptLibraryData> UndoAsync(LibraryLayout library, KeptLibraryData kept) => throw new NotSupportedException();

    public Task PutBackAsync(LibraryLayout library, KeptLibraryData replaced, KeptLibraryData? returnTo = null) => throw new NotSupportedException();

    public Task DiscardAsync(PreparedRestore prepared) => throw new NotSupportedException();

    public Task<string> CreateLibraryAsync(
        string path,
        string parentDirectory,
        string name,
        IReadOnlyList<string> leaveOutUnfinishedJobs,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
