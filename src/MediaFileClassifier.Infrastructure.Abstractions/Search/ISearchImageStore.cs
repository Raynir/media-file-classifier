using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// The pictures of the image searches in a library's search history (E09-S08): small upright copies, kept as files in its
/// <c>search-images</c> folder, so an image search can run again after the original was moved, deleted or only pasted.
/// The copy itself is made by <see cref="ISearchImageCopier"/> (MFC-1147); files stored before it, up to 512 px, still open.
/// </summary>
public interface ISearchImageStore
{
    /// <summary>
    /// Makes a copy of a picture with <see cref="ISearchImageCopier"/> and stores it under a new name.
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
