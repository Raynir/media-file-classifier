using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Collections;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Media.Thumbnails;

/// <summary>
/// Stores custom collection covers as WebP files in the library's <c>covers</c> folder (E11-S03-T03, D705). Decoding
/// and scaling reuse the thumbnail code; each cover gets a new random name, so a changed cover never serves a stale file.
/// </summary>
/// <param name="logger">Logger.</param>
public sealed partial class CollectionCoverStore(ILogger<CollectionCoverStore> logger) : ICollectionCoverStore
{
    private const string Extension = ".webp";

    /// <inheritdoc />
    public async Task<string> SaveAsync(LibraryLayout library, string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        // Decoding is CPU work, so it runs on the thread pool, not the caller's.
        var image = await Task.Run(() => Encode(sourcePath, cancellationToken), cancellationToken).ConfigureAwait(false);
        var name = Guid.NewGuid().ToString("N") + Extension;
        var path = library.GetCoverPath(name);
        var temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(library.CoversDirectory);
            await File.WriteAllBytesAsync(temporary, image, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            throw new CoverImageException(CoverImageProblem.Unreadable, ex);
        }

        return name;
    }

    /// <inheritdoc />
    public string? Find(LibraryLayout library, string fileName)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var path = library.GetCoverPath(fileName);
        return File.Exists(path) ? path : null;
    }

    /// <inheritdoc />
    public int DeleteUnused(LibraryLayout library, IReadOnlySet<string> keep)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(keep);

        if (!Directory.Exists(library.CoversDirectory))
        {
            return 0;
        }

        var deleted = 0;
        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(library.CoversDirectory)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The drive went away; a later change cleans up.
            LogDeleteFailed(logger, library.CoversDirectory, ex);
            return 0;
        }

        foreach (var file in files)
        {
            if (keep.Contains(Path.GetFileName(file)))
            {
                continue;
            }

            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Open elsewhere; the next change or delete removes it.
                LogDeleteFailed(logger, file, ex);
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

    private static byte[] Encode(string sourcePath, CancellationToken cancellationToken)
    {
        SKData data;
        try
        {
            var info = new FileInfo(sourcePath);
            if (info.Length > ICollectionCoverStore.MaxFileBytes)
            {
                throw new CoverImageException(CoverImageProblem.TooLarge);
            }

            data = SKData.Create(sourcePath) ?? throw new CoverImageException(CoverImageProblem.Unreadable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CoverImageException(CoverImageProblem.Unreadable, ex);
        }

        using (data)
        {
            using var codec = SKCodec.Create(data) ?? throw new CoverImageException(CoverImageProblem.Unsupported);
            var size = codec.Info.Size;
            if ((long)size.Width * size.Height > ICollectionCoverStore.MaxMegapixels * 1_000_000L)
            {
                throw new CoverImageException(CoverImageProblem.TooLarge);
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var decoded = SkiaDecoding.DecodeStill(codec, ICollectionCoverStore.LongestEdge * 2, ICollectionCoverStore.LongestEdge);
                using var upright = OrientationTransform.Apply(decoded, (ImageOrientation)(int)codec.EncodedOrigin);
                using var scaled = ThumbnailEncoder.ScaleDown(upright, ICollectionCoverStore.LongestEdge);
                using var encoded = (scaled ?? upright).Encode(SKEncodedImageFormat.Webp, ThumbnailEncoder.Quality)
                    ?? throw new CoverImageException(CoverImageProblem.Unsupported);
                return encoded.ToArray();
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or NotSupportedException)
            {
                throw new CoverImageException(CoverImageProblem.Unsupported, ex);
            }
            catch (OutOfMemoryException ex)
            {
                throw new CoverImageException(CoverImageProblem.TooLarge, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the cover file {Path}")]
    private static partial void LogDeleteFailed(ILogger logger, string path, Exception exception);
}
