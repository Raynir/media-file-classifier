using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages;

/// <summary>
/// The library package exports of this app run (E07-S08-T01): each export's request, kept in memory only, and the
/// running export's progress for the export dialog (T02). Because requests aren't stored, an export job left over from
/// an earlier run of the app fails as interrupted instead of starting again by itself (user's choice, 2026-12-20).
/// </summary>
public sealed class PackageExports
{
    private readonly ConcurrentDictionary<Guid, PackageExportRequest> requests = new();
    private LibraryPackageProgress? progress;

    /// <summary>
    /// Raised, on any thread, when <see cref="Progress"/> or <see cref="LastOutcome"/> changes.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the running export's progress, or <see langword="null"/> when none runs.
    /// </summary>
    public LibraryPackageProgress? Progress => Volatile.Read(ref progress);

    /// <summary>
    /// Gets how the last export of this app run ended, or <see langword="null"/> before the first one ends.
    /// </summary>
    public PackageExportOutcome? LastOutcome { get; private set; }

    /// <summary>
    /// Keeps a request for the job that runs it, forgetting those of earlier exports, which have ended.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The request's ID, the work item's payload.</returns>
    public Guid Register(PackageExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        requests.Clear();
        var id = Guid.NewGuid();
        requests[id] = request;
        return id;
    }

    /// <summary>
    /// Finds a request. It stays until the export ends, so a paused export that resumes runs again from the start.
    /// </summary>
    /// <param name="id">The request's ID.</param>
    /// <returns>The request, or <see langword="null"/> when it's from an earlier run of the app.</returns>
    public PackageExportRequest? Find(Guid id) => requests.TryGetValue(id, out var request) ? request : null;

    /// <summary>
    /// Records the running export's progress.
    /// </summary>
    /// <param name="current">The progress.</param>
    public void Report(LibraryPackageProgress current)
    {
        Volatile.Write(ref progress, current);
        RaiseChanged();
    }

    /// <summary>
    /// Records how an export ended and forgets its request.
    /// </summary>
    /// <param name="id">The request's ID.</param>
    /// <param name="outcome">How it ended.</param>
    public void End(Guid id, PackageExportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        requests.TryRemove(id, out _);
        LastOutcome = outcome;
        Volatile.Write(ref progress, null);
        RaiseChanged();
    }

    // A throwing subscriber (a UI marshalling error at shutdown) must not fail the export or skip its bookkeeping.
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
/// An export to run.
/// </summary>
/// <param name="Options">What to export.</param>
/// <param name="DestinationPath">The file to create or replace.</param>
/// <param name="Format">What to write.</param>
public sealed record PackageExportRequest(LibraryPackageOptions Options, string DestinationPath, ExportFormat Format = ExportFormat.Package);

/// <summary>
/// How an export ended.
/// </summary>
/// <param name="DestinationPath">The package file.</param>
/// <param name="Result">What was written, when it succeeded.</param>
/// <param name="Error">Why it failed, in English for the log, when it failed.</param>
public sealed record PackageExportOutcome(string DestinationPath, LibraryPackageResult? Result, string? Error = null)
{
    /// <summary>
    /// Gets whether the package was written.
    /// </summary>
    public bool Succeeded => Result is not null;
}
