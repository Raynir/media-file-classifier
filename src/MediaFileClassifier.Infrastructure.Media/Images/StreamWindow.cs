namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Reads parts of a seekable file at offsets taken from the file itself, so none of them can be trusted.
/// </summary>
/// <param name="content">The seekable file. Its position changes.</param>
internal sealed class StreamWindow(Stream content)
{
    /// <summary>
    /// Gets the file's length.
    /// </summary>
    public long Length { get; } = content.Length;

    /// <summary>
    /// Checks that a part lies inside the file.
    /// </summary>
    /// <param name="offset">Where it starts.</param>
    /// <param name="length">How long it is.</param>
    /// <returns>Whether the whole part exists.</returns>
    public bool Contains(long offset, long length) => offset >= 0 && length >= 0 && offset <= Length && length <= Length - offset;

    /// <summary>
    /// Fills a buffer from an offset.
    /// </summary>
    /// <param name="offset">Where to read.</param>
    /// <param name="buffer">The buffer to fill.</param>
    /// <returns><see langword="false"/> when the part isn't completely inside the file.</returns>
    public bool TryRead(long offset, Span<byte> buffer)
    {
        if (!Contains(offset, buffer.Length))
        {
            return false;
        }

        content.Position = offset;
        return content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;
    }
}
