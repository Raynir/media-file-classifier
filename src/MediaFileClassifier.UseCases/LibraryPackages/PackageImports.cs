using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages;

/// <summary>
/// The metadata imports of this app run (E07-S09-T03): each import's package path, kept in memory only, and the running
/// import's progress for the import dialog (T04). Because requests aren't stored, an import job left over from an earlier
/// run of the app fails as interrupted instead of starting again by itself, like an export.
/// </summary>
public sealed class PackageImports
{
    private readonly ConcurrentDictionary<Guid, string> requests = new();
    private PackageImportProgress? progress;
    private PackageImportOutcome? lastOutcome;

    /// <summary>
    /// Raised, on any thread, when <see cref="Progress"/> or <see cref="LastOutcome"/> changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the running import's progress, or <see langword="null"/> when none runs.
    /// </summary>
    public PackageImportProgress? Progress => Volatile.Read(ref progress);

    /// <summary>
    /// Gets how the last import of this app run ended, or <see langword="null"/> before the first one ends. A cancelled
    /// import has no outcome: the job's state tells it.
    /// </summary>
    public PackageImportOutcome? LastOutcome => Volatile.Read(ref lastOutcome);

    /// <summary>
    /// Keeps a request for the job that runs it. Other requests stay: an import of another library may wait to be resumed.
    /// </summary>
    /// <param name="packagePath">The package file.</param>
    /// <returns>The request's ID, the work item's payload.</returns>
    public Guid Register(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        var id = Guid.NewGuid();
        requests[id] = packagePath;
        return id;
    }

    /// <summary>
    /// Finds a request. It stays until the import ends, so a paused import that resumes runs again from the start.
    /// </summary>
    /// <param name="id">The request's ID.</param>
    /// <returns>The package file, or <see langword="null"/> when the request is from an earlier run of the app.</returns>
    public string? Find(Guid id) => requests.TryGetValue(id, out var path) ? path : null;

    /// <summary>
    /// Records the running import's progress.
    /// </summary>
    /// <param name="current">The progress, or <see langword="null"/> when the import was cancelled or paused.</param>
    public void Report(PackageImportProgress? current)
    {
        Volatile.Write(ref progress, current);
        RaiseChanged();
    }

    /// <summary>
    /// Records how an import ended and forgets its request.
    /// </summary>
    /// <param name="id">The request's ID.</param>
    /// <param name="outcome">How it ended.</param>
    public void End(Guid id, PackageImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        requests.TryRemove(id, out _);
        Volatile.Write(ref lastOutcome, outcome);
        Volatile.Write(ref progress, null);
        RaiseChanged();
    }

    /// <summary>
    /// Drops the last outcome: what it says about the library is no longer true after an undo.
    /// </summary>
    public void Forget()
    {
        Volatile.Write(ref lastOutcome, null);
        RaiseChanged();
    }

    // A throwing subscriber (a UI marshalling error at shutdown) must not fail the import or skip its bookkeeping.
    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
            // Nothing to do: the next change raises it again.
        }
    }
}

/// <summary>
/// The steps of an import, in order.
/// </summary>
public enum PackageImportStage
{
    /// <summary>
    /// Making the backup that Undo restores (D931).
    /// </summary>
    Backup,

    /// <summary>
    /// Copying the package into the library folder and checking it.
    /// </summary>
    Reading,

    /// <summary>
    /// Finding the library's items for the package's.
    /// </summary>
    Matching,

    /// <summary>
    /// Merging the matched items, their embeddings, the collections and the saved searches.
    /// </summary>
    Merging,

    /// <summary>
    /// The merge is saved: storing the report. Cancelling has no effect any more.
    /// </summary>
    Finishing,
}

/// <summary>
/// How far an import is.
/// </summary>
/// <param name="Stage">The current step.</param>
/// <param name="Done">Items done in this step.</param>
/// <param name="Total">Items of this step, or 0 when the step isn't counted.</param>
public sealed record PackageImportProgress(PackageImportStage Stage, int Done = 0, int Total = 0);

/// <summary>
/// Why an import failed.
/// </summary>
public enum PackageImportFailure
{
    /// <summary>
    /// The backup couldn't be made, so the import didn't start.
    /// </summary>
    BackupFailed,

    /// <summary>
    /// The drive is full, so the backup couldn't be made and the import didn't start.
    /// </summary>
    BackupNoSpace,

    /// <summary>
    /// The backups folder isn't writable, so the backup couldn't be made and the import didn't start.
    /// </summary>
    BackupNotWritable,

    /// <summary>
    /// The package can't be read any more, or changed since it was chosen. <see cref="PackageImportOutcome.Refusal"/>
    /// says why, when the reader refused it.
    /// </summary>
    PackageUnreadable,

    /// <summary>
    /// Something else, before the merge was saved.
    /// </summary>
    Failed,

    /// <summary>
    /// The merge was saved, but its report couldn't be stored. The backup is kept.
    /// </summary>
    ReportNotStored,
}

/// <summary>
/// How an import ended.
/// </summary>
/// <param name="PackagePath">The package file the user chose.</param>
/// <param name="Result">What was imported, when it succeeded.</param>
/// <param name="Failure">Why it failed, when it did.</param>
/// <param name="Refusal">Why the reader refused the package, when it did.</param>
/// <param name="Error">What failed, in English for the log and Copy details.</param>
public sealed record PackageImportOutcome(
    string PackagePath,
    PackageImportResult? Result,
    PackageImportFailure? Failure = null,
    LibraryPackageProblem? Refusal = null,
    string? Error = null)
{
    /// <summary>
    /// Gets the drive of the backups folder, when the import failed because that drive is full.
    /// </summary>
    public string? BackupDrive { get; init; }

    /// <summary>
    /// Gets whether the import succeeded.
    /// </summary>
    public bool Succeeded => Result is not null;

    /// <summary>
    /// Gets the backup from before the import, when it's kept although the import failed.
    /// </summary>
    public string? BackupPath { get; init; }

    /// <summary>
    /// Gets whether the import changed the library. A failure before the merge was saved left it as it was.
    /// </summary>
    public bool LibraryChanged => Succeeded || Failure == PackageImportFailure.ReportNotStored;
}

/// <summary>
/// What an import did, for its closing message. The details are in the stored report.
/// </summary>
/// <param name="ImportId">The report's import.</param>
/// <param name="MatchedCount">Package items matched automatically.</param>
/// <param name="NeedsReviewCount">Package items with a match to confirm.</param>
/// <param name="UnmatchedCount">Package items without a match.</param>
/// <param name="ConflictCount">Conflicts that kept the library's value.</param>
public sealed record PackageImportResult(Guid ImportId, int MatchedCount, int NeedsReviewCount, int UnmatchedCount, int ConflictCount);
