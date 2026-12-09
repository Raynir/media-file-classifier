using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Thumbnails;

/// <summary>
/// Stores the pictures of the image searches in the search history (E09-S08) as WebP files in the library's
/// <c>search-images</c> folder. Each copy gets a new random name, so a file is never rewritten while it is read.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed partial class SearchImageStore(ILogger<SearchImageStore> logger) : ISearchImageStore
{
    private const string Extension = ".webp";

    // The search accepts at most 64 MiB of file (LoadReferenceImageQuery.MaxBytes); the pixels get the covers' limit.
    private const long MaxPixels = 64 * 1_000_000L;

    /// <inheritdoc />
    public async Task<string?> SaveAsync(LibraryLayout library, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);

        // Decoding is CPU work, so it runs on the thread pool, not the caller's.
        var image = await Task.Run(() => Encode(content), cancellationToken).ConfigureAwait(false);
        if (image is null)
        {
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
        foreach (var file in files.Where(file => !keep.Contains(Path.GetFileName(file))))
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

    private byte[]? Encode(ReadOnlyMemory<byte> content)
    {
        try
        {
            using var data = SKData.CreateCopy(content.Span);
            using var codec = SKCodec.Create(data);
            if (codec is null || (long)codec.Info.Width * codec.Info.Height > MaxPixels)
            {
                LogUnusable();
                return null;
            }

            return SmallImageCopy.Encode(codec, ISearchImageStore.LongestEdge);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
        {
            LogUnusable(ex);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't store the picture of an image search")]
    private partial void LogSaveFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The picture of an image search can't be copied for the history")]
    private partial void LogUnusable(Exception? exception = null);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the search picture {Path}")]
    private partial void LogDeleteFailed(string path, Exception exception);
}
