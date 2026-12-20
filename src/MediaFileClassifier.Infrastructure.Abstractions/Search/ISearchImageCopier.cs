namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// Makes the small copy of a reference picture that an image search keeps (MFC-1147): a saved search stores it as a blob
/// (E09-S09-T01) and the search history as a file (E09-S08), so the search still runs after the original moves and can
/// be encoded again when the search model changes. It is the one service that makes these copies.
/// </summary>
public interface ISearchImageCopier
{
    /// <summary>
    /// The longest edge of a copy, in pixels.
    /// </summary>
    public const int LongestEdge = 256;

    /// <summary>
    /// Makes a copy of about <see cref="LongestEdge"/> pixels on its long side, upright, as WebP. An animated picture
    /// gives its first frame. A still WebP that is already that small and upright comes back as it is, so a picture that
    /// is copied again (saved from the history, or opened from a saved search) loses no quality.
    /// </summary>
    /// <param name="picture">The encoded picture.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The copy's WebP bytes, or <see langword="null"/> when the picture can't be decoded.</returns>
    Task<byte[]?> CopyAsync(ReadOnlyMemory<byte> picture, CancellationToken cancellationToken);
}
