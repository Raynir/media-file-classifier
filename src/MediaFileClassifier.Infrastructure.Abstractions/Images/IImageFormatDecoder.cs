using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;

namespace MediaFileClassifier.Infrastructure.Abstractions.Images;

/// <summary>
/// Decodes one picture format that SkiaSharp can't read. <see cref="IImageConverter"/> uses the registered decoders, so
/// a new format is one more registration.
/// </summary>
public interface IImageFormatDecoder
{
    /// <summary>
    /// Gets the capability that tells whether the format can be decoded on this device (E01-S07-T03).
    /// </summary>
    CapabilityDefinition Capability { get; }

    /// <summary>
    /// Gets why the format can't be decoded on this device, or <see langword="null"/> when it can.
    /// </summary>
    CapabilityReason? UnavailableReason { get; }

    /// <summary>
    /// Checks a file's leading bytes against the format's signature.
    /// </summary>
    /// <param name="header">The first bytes of the file, up to <see cref="HeaderLength"/>.</param>
    /// <returns><see langword="true"/> when the content is this format.</returns>
    bool Matches(ReadOnlySpan<byte> header);

    /// <summary>
    /// Checks the rest of the file, for a format that shares its signature with another one: many RAW files start like
    /// any TIFF. Called only when <see cref="Matches"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="content">The seekable file, positioned at the start. Its position may change.</param>
    /// <returns><see langword="true"/> when the content is this format.</returns>
    bool MatchesContent(Stream content) => true;

    /// <summary>
    /// Decodes the picture, the first page of a file with several, into a file format SkiaSharp reads.
    /// </summary>
    /// <param name="content">The seekable file, positioned at the start.</param>
    /// <param name="upright">Whether to apply the file's orientation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The picture file.</returns>
    /// <exception cref="InvalidDataException">The picture is damaged, too large, or uses an unsupported variant.</exception>
    byte[] Decode(Stream content, bool upright, CancellationToken cancellationToken);

    /// <summary>
    /// The number of leading bytes <see cref="Matches"/> gets.
    /// </summary>
    public const int HeaderLength = 64;
}
