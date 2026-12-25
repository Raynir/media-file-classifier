using MediaFileClassifier.Infrastructure.Abstractions.Images;
using MediaFileClassifier.Infrastructure.Media.Images;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// The picture conversion the app registers, for tests that create decoding components by hand.
/// </summary>
public static class TestImages
{
    /// <summary>
    /// Gets the converter with the app's decoders.
    /// </summary>
    public static IImageConverter Converter { get; } = new ImageConverter([new RawImageDecoder(), new TiffImageDecoder()]);
}
