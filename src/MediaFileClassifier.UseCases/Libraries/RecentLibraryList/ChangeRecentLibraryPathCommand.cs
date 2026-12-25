using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RecentLibraryList;

/// <summary>
/// Points a recent library to the folder it was moved to ("Find folder…", D1012), if that folder holds the same library.
/// Doesn't open it.
/// </summary>
/// <param name="LibraryDirectory">The entry's present folder.</param>
/// <param name="NewDirectory">The folder the user picked.</param>
public sealed record ChangeRecentLibraryPathCommand(string LibraryDirectory, string NewDirectory) : IRequest<ChangeRecentLibraryPathResult>;

/// <summary>
/// Outcome of <see cref="ChangeRecentLibraryPathCommand"/>.
/// </summary>
/// <param name="Outcome">Whether the entry was changed, and why not.</param>
/// <param name="FoundName">The name of the library in the picked folder, when there is one.</param>
public sealed record ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome Outcome, string? FoundName = null);

/// <summary>
/// Whether a recent library's path was changed.
/// </summary>
public enum ChangeRecentLibraryPathOutcome
{
    /// <summary>
    /// The entry has the new path.
    /// </summary>
    Changed,

    /// <summary>
    /// The picked folder holds another library.
    /// </summary>
    OtherLibrary,

    /// <summary>
    /// The picked folder isn't a library.
    /// </summary>
    NotALibrary,

    /// <summary>
    /// The picked folder couldn't be read.
    /// </summary>
    NotReadable,

    /// <summary>
    /// The entry isn't in the list any more.
    /// </summary>
    NotInList,
}

/// <summary>
/// Handles <see cref="ChangeRecentLibraryPathCommand"/>.
/// </summary>
/// <param name="settings">App settings, with the list.</param>
/// <param name="store">Reads which library the picked folder holds.</param>
/// <param name="logger">Logger.</param>
public sealed class ChangeRecentLibraryPathCommandHandler(
    ISettingsService settings,
    ILibraryStore store,
    ILogger<ChangeRecentLibraryPathCommandHandler> logger) : IRequestHandler<ChangeRecentLibraryPathCommand, ChangeRecentLibraryPathResult>
{
    /// <inheritdoc />
    public async Task<ChangeRecentLibraryPathResult> Handle(ChangeRecentLibraryPathCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (RecentLibraries.Find(settings, request.LibraryDirectory) is not { } entry)
        {
            return new ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome.NotInList);
        }

        LibraryIdentity found;
        try
        {
            found = await store.ReadIdentityAsync(request.NewDirectory, cancellationToken).ConfigureAwait(false);
        }
        catch (LibraryOpenException ex)
        {
            logger.LogInformation(ex, "{Folder} doesn't hold a library", request.NewDirectory);
            return new ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome.NotALibrary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't read the library in {Folder}", request.NewDirectory);
            return new ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome.NotReadable);
        }

        // An entry from before IDs were stored, whose library went missing before it could get one, is matched by name.
        var isSame = entry.LibraryId is { } id ? id == found.Id.Value : string.Equals(entry.Name, found.Name, StringComparison.CurrentCultureIgnoreCase);
        if (!isSame)
        {
            return new ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome.OtherLibrary, found.Name);
        }

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.NewDirectory));
        RecentLibraries.Change(settings, request.LibraryDirectory, old => old with { Path = path, Name = found.Name, LibraryId = found.Id.Value });
        return new ChangeRecentLibraryPathResult(ChangeRecentLibraryPathOutcome.Changed, found.Name);
    }
}
