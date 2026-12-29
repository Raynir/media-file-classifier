using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

/// <summary>
/// The libraries the app is backing up, so it backs up each of them once at a time: a second backup would remove the
/// first one's temporary files. A singleton, not a static field, so that each service provider has its own (MFC-1234).
/// </summary>
public sealed class RunningBackups
{
    private readonly ConcurrentDictionary<Id<Library>, byte> running = new();

    /// <summary>
    /// Marks a library as being backed up.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <returns><see langword="false"/> when it is being backed up already.</returns>
    public bool TryStart(Id<Library> library) => running.TryAdd(library, 0);

    /// <summary>
    /// Marks a library's backup as ended.
    /// </summary>
    /// <param name="library">The library.</param>
    public void End(Id<Library> library) => running.TryRemove(library, out _);
}
