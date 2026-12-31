namespace MediaFileClassifier.Infrastructure.Abstractions.Frames;

/// <summary>
/// The pixels of a sampled frame, in memory or in a temporary file. A long video has far more pixels than fit in memory
/// (MFC-1244), so read a frame when it's needed and let go of it before the next one.
/// </summary>
public abstract class FramePixels
{
    /// <summary>
    /// Gets the size in bytes.
    /// </summary>
    public abstract int Length { get; }

    /// <summary>
    /// Wraps pixels that stay in memory.
    /// </summary>
    /// <param name="pixels">RGBA, row-major.</param>
    /// <returns>The pixels.</returns>
    public static FramePixels InMemory(ReadOnlyMemory<byte> pixels) => new MemoryPixels(pixels);

    /// <summary>
    /// Reads the pixels. Those in a file are read again on each call, into memory of their own.
    /// </summary>
    /// <returns>RGBA, row-major.</returns>
    /// <exception cref="ObjectDisposedException">The pixels were in the temporary file of a disposed <see cref="FrameSample"/>.</exception>
    /// <exception cref="IOException">The temporary file can't be read.</exception>
    public abstract ReadOnlyMemory<byte> Read();

    /// <summary>
    /// Copies the pixels without memory of their own in between.
    /// </summary>
    /// <param name="destination">Where to, at least <see cref="Length"/> bytes.</param>
    /// <exception cref="ObjectDisposedException">The pixels were in the temporary file of a disposed <see cref="FrameSample"/>.</exception>
    /// <exception cref="IOException">The temporary file can't be read.</exception>
    public virtual void CopyTo(Span<byte> destination) => Read().Span.CopyTo(destination);

    private sealed class MemoryPixels(ReadOnlyMemory<byte> pixels) : FramePixels
    {
        public override int Length => pixels.Length;

        public override ReadOnlyMemory<byte> Read() => pixels;
    }
}
