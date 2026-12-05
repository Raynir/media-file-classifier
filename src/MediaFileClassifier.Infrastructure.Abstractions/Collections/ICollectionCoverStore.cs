using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.Infrastructure.Abstractions.Collections;

/// <summary>
/// The custom collection covers of a library (E11-S03-T03, D705): small copies of images the user picked from outside the
/// library, kept as files in its <c>covers</c> folder so they survive the original being moved or deleted. The original is
/// only read, never changed, and is not added to the library.
/// </summary>
public interface ICollectionCoverStore
{
    /// <summary>
    /// The longest edge of a stored cover, in pixels.
    /// </summary>
    public const int LongestEdge = 256;

    /// <summary>
    /// The largest picture accepted, in megapixels.
    /// </summary>
    public const int MaxMegapixels = 64;

    /// <summary>
    /// The largest file accepted, in bytes.
    /// </summary>
    public const long MaxFileBytes = 100L * 1024 * 1024;

    /// <summary>
    /// Reads an image, makes a copy of about <see cref="LongestEdge"/> pixels on its long side, upright, and stores it
    /// under a new name. An animated image gives its first frame.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="sourcePath">The image file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored file's name.</returns>
    /// <exception cref="CoverImageException">The file can't be used.</exception>
    Task<string> SaveAsync(LibraryLayout library, string sourcePath, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the path of a stored cover.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="fileName">The stored file's name.</param>
    /// <returns>The full path, or <see langword="null"/> when the file is gone.</returns>
    string? Find(LibraryLayout library, string fileName);

    /// <summary>
    /// Deletes every stored cover not named in <paramref name="keep"/>, e.g. the one a change replaced or those of a
    /// deleted collection, and any half-written file. A file that can't be deleted is left for the next time.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="keep">The names of the covers still in use.</param>
    /// <returns>The number of files deleted.</returns>
    int DeleteUnused(LibraryLayout library, IReadOnlySet<string> keep);
}

/// <summary>
/// Why an image can't be a cover.
/// </summary>
public enum CoverImageProblem
{
    /// <summary>The file can't be read, e.g. it is gone or locked.</summary>
    Unreadable,

    /// <summary>The file isn't a picture the app can decode.</summary>
    Unsupported,

    /// <summary>The file is over 100 MB or the picture over 64 megapixels.</summary>
    TooLarge,
}

/// <summary>
/// The chosen image can't be used as a cover; the cover stays as it was.
/// </summary>
public sealed class CoverImageException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CoverImageException"/> class.
    /// </summary>
    /// <param name="problem">What is wrong with the image.</param>
    /// <param name="inner">The error behind it, if any.</param>
    public CoverImageException(CoverImageProblem problem, Exception? inner = null)
        : base($"The image can't be used as a cover: {problem}.", inner) => Problem = problem;

    /// <summary>
    /// Gets what is wrong with the image.
    /// </summary>
    public CoverImageProblem Problem { get; }
}
