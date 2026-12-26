using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Finds the libraries the app knows on this computer: the open one and the recent ones.
/// </summary>
internal static class KnownLibraries
{
    /// <summary>
    /// Finds the folder of a library by its ID. Its folder is read, so one that is gone, or whose drive isn't connected,
    /// isn't found.
    /// </summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="session">The open library.</param>
    /// <param name="settings">App settings, with the recent libraries.</param>
    /// <param name="store">Reads which library a folder holds.</param>
    /// <param name="cancellationToken">Cancels it, also while a drive doesn't answer.</param>
    /// <returns>The <c>&lt;name&gt;.mfc</c> folder, or <c>null</c>.</returns>
    public static async Task<string?> FindAsync(
        Id<Library> libraryId,
        ILibrarySession session,
        ISettingsService settings,
        ILibraryStore store,
        CancellationToken cancellationToken)
    {
        if (session.Current is { } open && open.Library.Id == libraryId)
        {
            return open.Layout.RootDirectory;
        }

        // At once, because each drive that doesn't answer takes long.
        var found = await Task.WhenAll((settings.Current.RecentLibraries ?? [])
            .Where(entry => entry.LibraryId is null || entry.LibraryId == libraryId.Value)
            .Select(async entry => await HoldsAsync(entry.Path, libraryId, store, cancellationToken).ConfigureAwait(false) ? entry.Path : null)).ConfigureAwait(false);
        return found.FirstOrDefault(path => path is not null);
    }

    private static async Task<bool> HoldsAsync(string path, Id<Library> libraryId, ILibraryStore store, CancellationToken cancellationToken)
    {
        try
        {
            return (await store.ReadIdentityAsync(path, cancellationToken).ConfigureAwait(false)).Id == libraryId;
        }
        catch (Exception exception) when (exception is LibraryOpenException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
