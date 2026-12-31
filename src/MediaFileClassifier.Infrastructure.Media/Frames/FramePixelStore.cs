using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using Microsoft.Win32.SafeHandles;

namespace MediaFileClassifier.Infrastructure.Media.Frames;

/// <summary>
/// Holds the pixels of one item's kept frames within a fixed amount of memory, however many there are (MFC-1244). Up to
/// <see cref="DefaultMemoryLimit"/> they stay in memory. Past it all of them move to one temporary file, uncompressed,
/// so the memory is free for the analyzers. The system deletes the file when it's closed, on Windows also after a crash.
/// </summary>
/// <param name="memoryLimit">The most bytes to keep in memory.</param>
/// <param name="openFile">Opens the temporary file, or <c>null</c> for one in the system's temporary folder.</param>
/// <param name="freeSpace">
/// Gets the free bytes on the file's drive, or <c>null</c> when they can't be told; <c>null</c> to ask the drive of the
/// system's temporary folder.
/// </param>
internal sealed class FramePixelStore(
    long memoryLimit = FramePixelStore.DefaultMemoryLimit, Func<SafeFileHandle>? openFile = null, Func<long?>? freeSpace = null) : IDisposable
{
    /// <summary>
    /// The most bytes kept in memory. The 16 frames of the default limit fit at any shape (1024 x 1024 takes 4.2 MB), so
    /// they never need the file.
    /// </summary>
    public const long DefaultMemoryLimit = 80_000_000;

    /// <summary>
    /// The bytes that always stay free on the file's drive, often the system's: a frame that would take them isn't
    /// written.
    /// </summary>
    public const long ReservedSpace = 1_000_000_000;

    private readonly Func<long?> freeSpace = freeSpace ?? (() => FreeSpace(Path.GetTempPath()));
    private readonly Func<SafeFileHandle> openFile = openFile ?? (() => OpenFile(Path.GetTempPath()));
    private readonly List<StoredPixels> inMemory = [];
    private SafeFileHandle? file;
    private long bytesInFile;
    private bool disposed;

    /// <summary>
    /// Gets how many bytes are kept in memory.
    /// </summary>
    public long BytesInMemory { get; private set; }

    /// <summary>
    /// Gets a value indicating whether no frame was added.
    /// </summary>
    public bool IsEmpty => file is null && inMemory.Count == 0;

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
    /// Gets the free bytes on a folder's drive: the drive in its path, also when the folder is a link to another one.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The bytes, or <c>null</c> when they can't be told, e.g. for a network share.</returns>
    public static long? FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Stores a frame's pixels.
    /// </summary>
    /// <param name="pixels">The pixels, copied.</param>
    /// <returns>The stored pixels, readable until the store is disposed.</returns>
    /// <exception cref="FrameStorageException">The temporary file can't be written, or its drive would have less than <see cref="ReservedSpace"/> left.</exception>
    public FramePixels Add(ReadOnlySpan<byte> pixels)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        if (file is null && BytesInMemory + pixels.Length <= memoryLimit)
        {
            var kept = new StoredPixels(pixels.ToArray());
            inMemory.Add(kept);
            BytesInMemory += pixels.Length;
            return kept;
        }

        try
        {
            if (file is null)
            {
                file = openFile();
                MoveToFile(file);
            }

            return new StoredPixels(file, Write(file, pixels), pixels.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FrameStorageException(ex.Message, ex);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        file?.Dispose();
    }

    private void MoveToFile(SafeFileHandle target)
    {
        foreach (var pixels in inMemory)
        {
            pixels.MoveTo(target, Write(target, pixels.Read().Span));
        }

        inMemory.Clear();
        BytesInMemory = 0;

        // The arrays just dropped are large objects, which the runtime may keep until the analyzers have allocated as
        // much again. One collection in the background, once per long video, keeps them from adding up.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }

    private long Write(SafeFileHandle target, ReadOnlySpan<byte> pixels)
    {
        // Asked for every frame: other videos and programs write to the drive too.
        if (freeSpace() is { } free && free - pixels.Length < ReservedSpace)
        {
            throw new IOException($"Less than 1 GB would stay free on the drive of {Path.GetTempPath()}");
        }

        var offset = bytesInFile;
        RandomAccess.Write(target, pixels, offset);
        bytesInFile += pixels.Length;
        return offset;
    }

    // In memory while there's an array, else in the file.
    private sealed class StoredPixels : FramePixels
    {
        private byte[]? array;
        private SafeFileHandle? file;
        private long offset;

        public StoredPixels(byte[] array)
        {
            this.array = array;
            Length = array.Length;
        }

        public StoredPixels(SafeFileHandle file, long offset, int length)
        {
            Length = length;
            MoveTo(file, offset);
        }

        public override int Length { get; }

        public void MoveTo(SafeFileHandle newFile, long newOffset)
        {
            file = newFile;
            offset = newOffset;
            array = null;
        }

        public override ReadOnlyMemory<byte> Read()
        {
            if (array is not null)
            {
                return array;
            }

            var pixels = GC.AllocateUninitializedArray<byte>(Length);
            CopyTo(pixels);
            return pixels;
        }

        public override void CopyTo(Span<byte> destination)
        {
            if (array is not null)
            {
                array.CopyTo(destination);
                return;
            }

            for (var read = 0; read < Length;)
            {
                var count = RandomAccess.Read(file!, destination[read..Length], offset + read);
                if (count == 0)
                {
                    throw new EndOfStreamException("The temporary file of the frames is shorter than expected.");
                }

                read += count;
            }
        }
    }
}
