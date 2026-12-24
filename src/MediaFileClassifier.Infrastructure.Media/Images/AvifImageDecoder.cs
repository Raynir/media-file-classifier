using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Decodes AVIF pictures (E03-S08-T02). The limit is half of HEIC's, because decoding takes far more memory: 1.4 GB for
/// 48 megapixels on Windows.
/// </summary>
/// <param name="codec">The operating system's codec.</param>
public sealed class AvifImageDecoder(IPlatformImageCodec codec)
    : PlatformImageDecoder(codec, PlatformImageFormat.Avif, KnownCapabilities.AvifImages, MaxPixels)
{
    /// <summary>
    /// The most pixels a picture may have.
    /// </summary>
    public const long MaxPixels = 100_000_000;
}
