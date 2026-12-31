using MediaFileClassifier.Infrastructure.Abstractions.Frames;

namespace MediaFileClassifier.Infrastructure.Tests.Analysis;

/// <summary>
/// Stands in for the storage of a sample's pixels: tells whether it was released, and its pixels can't be read after.
/// </summary>
internal sealed class FakeFrameStorage : IDisposable
{
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// Gets how many times pixels were read.
    /// </summary>
    public int Reads { get; private set; }

    public FramePixels Hold(FramePixels pixels) => new HeldPixels(this, pixels);

    public void Dispose() => IsDisposed = true;

    private sealed class HeldPixels(FakeFrameStorage storage, FramePixels pixels) : FramePixels
    {
        public override int Length => pixels.Length;

        public override ReadOnlyMemory<byte> Read()
        {
            ObjectDisposedException.ThrowIf(storage.IsDisposed, storage);
            storage.Reads++;
            return pixels.Read();
        }
    }
}
