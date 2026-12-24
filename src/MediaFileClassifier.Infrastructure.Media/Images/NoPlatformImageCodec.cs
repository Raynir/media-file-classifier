using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Stands in where the app has no codec for the platform, such as on Android for now: its formats are unavailable.
/// </summary>
public sealed class NoPlatformImageCodec : IPlatformImageCodec
{
    /// <inheritdoc/>
    public CapabilityReason? GetUnavailableReason(PlatformImageFormat format) => CapabilityReasons.NoImageCodecOnPlatform();

    /// <inheritdoc/>
    public IPlatformImage Open(Stream content, CancellationToken cancellationToken)
        => throw new InvalidDataException("This platform has no codec for the picture.");
}
