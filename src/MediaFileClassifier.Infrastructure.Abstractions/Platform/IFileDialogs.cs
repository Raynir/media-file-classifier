namespace MediaFileClassifier.Infrastructure.Abstractions.Platform;

/// <summary>
/// Asks the user for one file to save to or open, by its path (MFC-1186). The metadata export saves a package, CSV or
/// JSON file, and the import opens a package. Unlike <see cref="IPlatformServices.PickFilesAsync"/> the file needn't be
/// in a library folder, so the answer is a plain local path.
/// </summary>
public interface IFileDialogs
{
    /// <summary>
    /// Asks the user where to save a file, with a suggested name. The platform asks before replacing an existing file.
    /// </summary>
    /// <param name="request">What to ask for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The full path the user chose, or <see langword="null"/> when the user cancelled.</returns>
    Task<string?> PickSaveFileAsync(SaveFileRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the user to open one existing file.
    /// </summary>
    /// <param name="request">What to ask for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The full path of the file, or <see langword="null"/> when the user cancelled.</returns>
    Task<string?> PickOpenFileAsync(OpenFileRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// What the Save dialog asks for.
/// </summary>
/// <param name="Title">Title of the dialog.</param>
/// <param name="SuggestedName">File name to start with, with its extension, e.g. <c>My library.mfcpkg</c>.</param>
/// <param name="FileTypes">File types to offer; the first is selected and gives the default extension. Empty means all files.</param>
public sealed record SaveFileRequest(string Title, string SuggestedName, IReadOnlyList<FileTypeFilter> FileTypes);

/// <summary>
/// What the Open dialog asks for.
/// </summary>
/// <param name="Title">Title of the dialog.</param>
/// <param name="FileTypes">File types to offer; the first is selected. Empty means all files.</param>
public sealed record OpenFileRequest(string Title, IReadOnlyList<FileTypeFilter> FileTypes);
