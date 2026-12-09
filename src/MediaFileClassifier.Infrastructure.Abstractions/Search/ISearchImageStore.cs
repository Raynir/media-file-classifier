using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// The pictures of the image searches in a library's search history (E09-S08): small upright copies, kept as files in its
/// <c>search-images</c> folder, so an image search can run again after the original was moved, deleted or only pasted.
/// </summary>
public interface ISearchImageStore
{
    /// <summary>
    /// The longest edge of a stored copy, in pixels. The image embedding model reads 256 × 256, so a copy this size
    /// searches practically like the original.
    /// </summary>
    public const int LongestEdge = 512;

    /// <summary>
    /// Makes a copy of a picture of about <see cref="LongestEdge"/> pixels on its long side, upright, and stores it under
    /// a new name. An animated image gives its first frame.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="content">The picture's file content.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored file's name, or <see langword="null"/> when the picture can't be decoded or stored (logged).</returns>
    Task<string?> SaveAsync(LibraryLayout library, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the path of a stored copy.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="fileName">The stored file's name.</param>
    /// <returns>The full path, or <see langword="null"/> when the file is gone.</returns>
    string? Find(LibraryLayout library, string fileName);

    /// <summary>
    /// Deletes every stored copy not named in <paramref name="keep"/>, and any half-written file. A file that can't be
    /// deleted is left for the next time.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="keep">The names of the copies still in use.</param>
    /// <returns>The number of files deleted.</returns>
    int DeleteUnused(LibraryLayout library, IReadOnlySet<string> keep);
}
