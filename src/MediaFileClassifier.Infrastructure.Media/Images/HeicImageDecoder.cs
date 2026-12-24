using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Decodes HEIC and HEIF pictures (E03-S08-T01). The largest size is that of the largest phone photos, which take
/// about 1.3 GB on Windows.
/// </summary>
/// <param name="codec">The operating system's codec.</param>
public sealed class HeicImageDecoder(IPlatformImageCodec codec)
    : PlatformImageDecoder(codec, PlatformImageFormat.Heic, KnownCapabilities.HeicImages, MaxPixels)
{
    /// <summary>
    /// The most pixels a picture may have.
    /// </summary>
    public const long MaxPixels = 200_000_000;
}
