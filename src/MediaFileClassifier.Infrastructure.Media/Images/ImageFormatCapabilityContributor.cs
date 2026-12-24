using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Images;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// Reports which picture formats this device can decode (E03-S08, E01-S07-T03).
/// </summary>
/// <param name="decoders">The decoders of the formats SkiaSharp can't read.</param>
public sealed class ImageFormatCapabilityContributor(IEnumerable<IImageFormatDecoder> decoders) : ICapabilityContributor
{
    /// <inheritdoc/>
    public Task ContributeAsync(ICapabilityService capabilities, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        foreach (var decoder in decoders)
        {
            if (decoder.UnavailableReason is { } reason)
            {
                capabilities.SetUnavailable(decoder.Capability, reason);
            }
            else
            {
                capabilities.SetAvailable(decoder.Capability);
            }
        }

        return Task.CompletedTask;
    }
}
