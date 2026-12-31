using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using Microsoft.Win32.SafeHandles;

namespace MediaFileClassifier.Infrastructure.Media.Frames;

/// <summary>
/// Holds the pixels of one item's kept frames within a fixed amount of memory, however many there are (MFC-1244): the
/// first ones in memory, and once <see cref="DefaultMemoryLimit"/> is reached the rest, uncompressed, in one temporary
/// file. The system deletes the file when it's closed, on Windows also after a crash.
/// </summary>
/// <param name="memoryLimit">The most bytes to keep in memory.</param>
/// <param name="openFile">Opens the temporary file, or <c>null</c> for one in the system's temporary folder.</param>
internal sealed class FramePixelStore(long memoryLimit = FramePixelStore.DefaultMemoryLimit, Func<SafeFileHandle>? openFile = null) : IDisposable
{
    /// <summary>
    /// The most bytes kept in memory. The 16 frames of the default limit fit at any shape (1024 x 1024 takes 4.2 MB), so
    /// they never need the file.
    /// </summary>
    public const long DefaultMemoryLimit = 80_000_000;

    private readonly Func<SafeFileHandle> openFile = openFile ?? (() => OpenFile(Path.GetTempPath()));
    private SafeFileHandle? file;
    private long bytesInFile;
    private bool disposed;

    /// <summary>
    /// Gets how many bytes are kept in memory.
    /// </summary>
    public long BytesInMemory { get; private set; }

    /// <summary>
    /// Creates a temporary file that is deleted when its handle is closed.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The handle, for reading and writing.</returns>
    public static SafeFileHandle OpenFile(string folder) => File.OpenHandle(
        Path.Combine(folder, $"mfc-frames-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew,
        FileAccess.ReadWrite,
        FileShare.None,
        FileOptions.DeleteOnClose);

    /// <summary>
    /// Stores a frame's pixels.
    /// </summary>
    /// <param name="pixels">The pixels, copied.</param>
    /// <returns>The stored pixels, readable until the store is disposed.</returns>
    /// <exception cref="IOException">The temporary file can't be written, e.g. the disk is full.</exception>
    public FramePixels Add(ReadOnlySpan<byte> pixels)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        if (BytesInMemory + pixels.Length <= memoryLimit)
        {
            BytesInMemory += pixels.Length;
            return FramePixels.InMemory(pixels.ToArray());
        }

        file ??= openFile();
        var offset = bytesInFile;
        RandomAccess.Write(file, pixels, offset);
        bytesInFile += pixels.Length;
        return new FilePixels(file, offset, pixels.Length);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        file?.Dispose();
    }

    private sealed class FilePixels(SafeFileHandle file, long offset, int length) : FramePixels
    {
        public override int Length => length;

        public override ReadOnlyMemory<byte> Read()
        {
            var pixels = GC.AllocateUninitializedArray<byte>(length);
            for (var read = 0; read < length;)
            {
                var count = RandomAccess.Read(file, pixels.AsSpan(read), offset + read);
                if (count == 0)
                {
                    throw new EndOfStreamException("The temporary file of the frames is shorter than expected.");
                }

                read += count;
            }

            return pixels;
        }
    }
}
