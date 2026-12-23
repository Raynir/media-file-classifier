using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Media.Thumbnails;

/// <summary>
/// Stores the pictures of the image searches in the search history (E09-S08) as WebP files in the library's
/// <c>search-images</c> folder. Each copy gets a new random name, so a file is never rewritten while it is read.
/// </summary>
/// <param name="copier">Makes the small copy of a picture (MFC-1147).</param>
/// <param name="logger">Logger.</param>
public sealed partial class SearchImageStore(ISearchImageCopier copier, ILogger<SearchImageStore> logger) : ISearchImageStore
{
    private const string Extension = ".webp";

    /// <inheritdoc />
    public async Task<string?> SaveAsync(LibraryLayout library, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);

        var image = await copier.CopyAsync(content, cancellationToken).ConfigureAwait(false);
        if (image is null)
        {
            LogUnusable();
            return null;
        }

        var name = Guid.NewGuid().ToString("N") + Extension;
        var path = library.GetSearchImagePath(name);
        var temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(library.SearchImagesDirectory);
            await File.WriteAllBytesAsync(temporary, image, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            LogSaveFailed(ex);
            return null;
        }
    }

    /// <inheritdoc />
    public string? Find(LibraryLayout library, string fileName)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var path = library.GetSearchImagePath(fileName);
        return File.Exists(path) ? path : null;
    }

    /// <inheritdoc />
    public int DeleteUnused(LibraryLayout library, IReadOnlySet<string> keep)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(keep);

        if (!Directory.Exists(library.SearchImagesDirectory))
        {
            return 0;
        }

        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(library.SearchImagesDirectory)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The drive went away; a later change cleans up.
            LogDeleteFailed(library.SearchImagesDirectory, ex);
            return 0;
        }

        var deleted = 0;
        foreach (var file in files.Where(file => !keep.Contains(Path.GetFileName(file)) && LibraryLayout.IsPictureCopyFileName(Path.GetFileName(file))))
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Open elsewhere; the next change removes it.
                LogDeleteFailed(file, ex);
            }
        }

        return deleted;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover .tmp is removed by the next clean-up.
            _ = ex;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't store the picture of an image search")]
    private partial void LogSaveFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The picture of an image search can't be copied for the history")]
    private partial void LogUnusable();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the search picture {Path}")]
    private partial void LogDeleteFailed(string path, Exception exception);
}
