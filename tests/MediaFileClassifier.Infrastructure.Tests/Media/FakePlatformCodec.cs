using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// A platform codec that returns the same picture for every file: a gradient, red to the right and green to the bottom.
/// </summary>
internal sealed class FakePlatformCodec : IPlatformImageCodec
{
    public HashSet<PlatformImageFormat> Missing { get; } = [];

    public (int Width, int Height) Size { get; set; } = (120, 80);

    public int Opened { get; private set; }

    public int Decoded { get; private set; }

    public CapabilityReason? GetUnavailableReason(PlatformImageFormat format)
        => Missing.Contains(format) ? CapabilityReasons.HeicExtensionsMissing() : null;

    public IPlatformImage Open(Stream content, CancellationToken cancellationToken)
    {
        Opened++;
        Assert.Equal(0, content.Position);
        return new Image(this);
    }

    private sealed class Image(FakePlatformCodec codec) : IPlatformImage
    {
        public int Width => codec.Size.Width;

        public int Height => codec.Size.Height;

        public byte[] ReadPixels(CancellationToken cancellationToken)
        {
            codec.Decoded++;
            var pixels = new byte[Width * Height * 4];
            for (var i = 0; i < Width * Height; i++)
            {
                pixels[(i * 4) + 1] = (byte)(i / Width * 255 / Height);
                pixels[(i * 4) + 2] = (byte)(i % Width * 255 / Width);
            }

            return pixels;
        }

        public void Dispose()
        {
        }
    }
}
