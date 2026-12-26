using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;

namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// The picture's format can't be decoded on this device, e.g. because a Windows codec isn't installed. The file itself
/// may be fine, so its item waits instead of failing.
/// </summary>
/// <param name="capability">The capability that is missing.</param>
public sealed class ImageDecoderUnavailableException(CapabilityDefinition capability)
    : NotSupportedException($"{capability.Name} can't be decoded on this device.")
{
    /// <summary>
    /// Gets the capability that is missing.
    /// </summary>
    public CapabilityDefinition Capability { get; } = capability;
}
