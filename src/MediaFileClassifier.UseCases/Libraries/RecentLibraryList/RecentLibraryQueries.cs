using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RecentLibraryList;

/// <summary>
/// Lists the recent libraries, most recent first, with whether each can be opened now (E02-S02-T02).
/// </summary>
public sealed record GetRecentLibrariesQuery : IRequest<IReadOnlyList<RecentLibraryItem>>;

/// <summary>
/// A recent library and whether it's reachable.
/// </summary>
/// <param name="Library">The list entry.</param>
/// <param name="IsAvailable">Whether its folder and database exist, e.g. its drive is connected.</param>
public sealed record RecentLibraryItem(RecentLibrary Library, bool IsAvailable);

/// <summary>
/// Removes a library from the recent list. The library itself isn't touched.
/// </summary>
/// <param name="LibraryDirectory">The library folder.</param>
public sealed record RemoveRecentLibraryCommand(string LibraryDirectory) : IRequest<RemovedRecentLibrary?>;

/// <summary>
/// An entry removed from the recent list, for Undo (<see cref="RestoreRecentLibraryCommand"/>).
/// </summary>
/// <param name="Library">The entry.</param>
/// <param name="WasLast">Whether it was the library to open on startup.</param>
public sealed record RemovedRecentLibrary(RecentLibrary Library, bool WasLast);

/// <summary>
/// Puts a removed entry back in its place in the recent list.
/// </summary>
/// <param name="Removed">What <see cref="RemoveRecentLibraryCommand"/> removed.</param>
public sealed record RestoreRecentLibraryCommand(RemovedRecentLibrary Removed) : IRequest;

/// <summary>
/// Lists the recent libraries, most recent first, without looking at their drives, so it always answers at once. Check
/// each row with <see cref="CheckRecentLibraryCommand"/>.
/// </summary>
public sealed record ListRecentLibrariesQuery : IRequest<IReadOnlyList<RecentLibrary>>;

/// <summary>
/// Checks in the background whether one recent library is reachable. Send one per row, at once: a drive that doesn't
/// answer holds up only its own row. Cancelling stops the wait at once. An entry without an ID gets it here.
/// </summary>
/// <param name="LibraryDirectory">The library folder.</param>
public sealed record CheckRecentLibraryCommand(string LibraryDirectory) : IRequest<bool>;

/// <summary>
/// Handles the recent list's queries and commands.
/// </summary>
/// <param name="settings">App settings, with the list.</param>
/// <param name="locations">Checks whether libraries are reachable.</param>
/// <param name="store">Reads the ID of an entry that has none.</param>
/// <param name="logger">Logger.</param>
public sealed class RecentLibraryHandlers(ISettingsService settings, ILibraryLocations locations, ILibraryStore store, ILogger<RecentLibraryHandlers> logger)
    : IRequestHandler<GetRecentLibrariesQuery, IReadOnlyList<RecentLibraryItem>>,
        IRequestHandler<ListRecentLibrariesQuery, IReadOnlyList<RecentLibrary>>,
        IRequestHandler<CheckRecentLibraryCommand, bool>,
        IRequestHandler<RemoveRecentLibraryCommand, RemovedRecentLibrary?>,
        IRequestHandler<RestoreRecentLibraryCommand>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<RecentLibraryItem>> Handle(GetRecentLibrariesQuery request, CancellationToken cancellationToken)
        => await Task.WhenAll((settings.Current.RecentLibraries ?? []).Select(
            async entry => new RecentLibraryItem(entry, await IsAvailableAsync(entry.Path, cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);

    /// <inheritdoc />
    public Task<IReadOnlyList<RecentLibrary>> Handle(ListRecentLibrariesQuery request, CancellationToken cancellationToken)
        => Task.FromResult(settings.Current.RecentLibraries ?? []);

    /// <inheritdoc />
    public async Task<bool> Handle(CheckRecentLibraryCommand request, CancellationToken cancellationToken)
    {
        var path = request.LibraryDirectory;
        if (!await IsAvailableAsync(path, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        if (RecentLibraries.Find(settings, path) is { LibraryId: null })
        {
            try
            {
                var identity = await store.ReadIdentityAsync(path, cancellationToken).ConfigureAwait(false);
                RecentLibraries.Change(settings, path, entry => entry with { LibraryId = entry.LibraryId ?? identity.Id.Value });
            }
            catch (Exception ex) when (ex is LibraryOpenException or IOException or UnauthorizedAccessException)
            {
                // The row works without it; opening the library says what's wrong with it.
                logger.LogInformation(ex, "Couldn't read the ID of the recent library {Library}", path);
            }
        }

        return true;
    }

    /// <inheritdoc />
    public Task<RemovedRecentLibrary?> Handle(RemoveRecentLibraryCommand request, CancellationToken cancellationToken)
        => Task.FromResult(RecentLibraries.Take(settings, request.LibraryDirectory));

    /// <inheritdoc />
    public Task Handle(RestoreRecentLibraryCommand request, CancellationToken cancellationToken)
    {
        RecentLibraries.PutBack(settings, request.Removed);
        return Task.CompletedTask;
    }

    // A drive that doesn't answer keeps its thread until Windows gives up; the caller waits only as long as it wants.
    private Task<bool> IsAvailableAsync(string path, CancellationToken cancellationToken) =>
        Task.Factory.StartNew(() => locations.IsAvailable(path), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .WaitAsync(cancellationToken);
}
