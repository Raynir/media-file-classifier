using System.Buffers.Binary;
using MediaFileClassifier.Infrastructure.Abstractions.Images;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// Tells HEIC and AVIF files from the other relatives of MP4 by the brands in their <c>ftyp</c> box (ISO/IEC 23008-12).
/// </summary>
internal static class HeifBrands
{
    /// <summary>
    /// The number of leading bytes that hold the brands of real files: the major brand and a dozen compatible ones.
    /// </summary>
    public const int HeaderLength = 64;

    /// <summary>
    /// Finds the format of a file.
    /// </summary>
    /// <param name="header">The first bytes of the file.</param>
    /// <returns>The format, or <see langword="null"/> for any other file, MP4 and QuickTime included.</returns>
    public static PlatformImageFormat? Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12 || !header[4..8].SequenceEqual("ftyp"u8))
        {
            return null;
        }

        var major = header[8..12];
        if (IsAvif(major))
        {
            return PlatformImageFormat.Avif;
        }

        if (IsHeic(major))
        {
            return PlatformImageFormat.Heic;
        }

        if (!major.SequenceEqual("mif1"u8) && !major.SequenceEqual("msf1"u8))
        {
            return null;
        }

        // A general HEIF brand says nothing about the coding; the compatible brands after it do.
        var end = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header), (uint)header.Length);
        for (var offset = 16; offset + 4 <= end; offset += 4)
        {
            if (IsAvif(header.Slice(offset, 4)))
            {
                return PlatformImageFormat.Avif;
            }
        }

        return PlatformImageFormat.Heic;
    }

    private static bool IsAvif(ReadOnlySpan<byte> brand) => brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8);

    // heic, heix, heim and heis are pictures; hevc, hevx, hevm and hevs are sequences.
    private static bool IsHeic(ReadOnlySpan<byte> brand)
        => (brand.StartsWith("hei"u8) && "cxms"u8.Contains(brand[3])) || (brand.StartsWith("hev"u8) && "cxms"u8.Contains(brand[3]));
}
