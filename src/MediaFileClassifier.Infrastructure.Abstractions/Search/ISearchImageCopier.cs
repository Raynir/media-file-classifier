namespace MediaFileClassifier.Infrastructure.Abstractions.Search;

/// <summary>
/// Makes the small copy of a reference picture that a saved image search keeps (E09-S09-T01), so the search still runs
/// after the original moves and can be encoded again when the search model changes.
/// </summary>
public interface ISearchImageCopier
{
    /// <summary>
    /// The longest edge of a copy, in pixels.
    /// </summary>
    public const int LongestEdge = 256;

    /// <summary>
    /// Makes a copy of about <see cref="LongestEdge"/> pixels on its long side, upright, as WebP. An animated picture
    /// gives its first frame.
    /// </summary>
    /// <param name="picture">The encoded picture.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The copy's WebP bytes, or <see langword="null"/> when the picture can't be decoded.</returns>
    Task<byte[]?> CopyAsync(ReadOnlyMemory<byte> picture, CancellationToken cancellationToken);
}
