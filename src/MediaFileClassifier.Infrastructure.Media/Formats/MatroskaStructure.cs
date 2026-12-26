using System.Numerics;
using System.Text;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using static MediaFileClassifier.Infrastructure.Media.Formats.StreamReading;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// Reads the document type and the track types of a Matroska or WebM file (RFC 8794, RFC 9559). Both are made of EBML
/// elements: an ID, a size and the data, with the ID and the size of variable length. Nothing is allocated by a size
/// from the file.
/// </summary>
internal static class MatroskaStructure
{
    /// <summary>
    /// The number of leading bytes that hold the EBML header of real files, which has about 40.
    /// </summary>
    public const int HeaderLength = 128;

    private const uint EbmlId = 0x1A45DFA3;
    private const uint DocTypeId = 0x4282;
    private const uint SegmentId = 0x18538067;
    private const uint TracksId = 0x1654AE6B;
    private const uint TrackEntryId = 0xAE;
    private const uint TrackTypeId = 0x83;
    private const int VideoTrackType = 1;

    /// <summary>
    /// The size of an element that ends where the next one of its level starts, as live recordings write.
    /// </summary>
    private const long UnknownSize = -1;

    /// <summary>
    /// The most elements read in search of the tracks. They normally come within the first ten.
    /// </summary>
    private const int MaxElements = 100_000;

    /// <summary>
    /// Reads the document type from the EBML header.
    /// </summary>
    /// <param name="header">The first bytes of the file.</param>
    /// <returns>The type, such as <c>matroska</c> or <c>webm</c>, or <see langword="null"/> for a file that isn't EBML.</returns>
    public static string? ReadDocType(ReadOnlySpan<byte> header)
    {
        var offset = 0;
        if (!TryReadElement(header, ref offset, out var id, out var size) || id != EbmlId)
        {
            return null;
        }

        var end = size == UnknownSize ? header.Length : (int)Math.Min(offset + size, header.Length);
        while (TryReadElement(header[..end], ref offset, out id, out size) && size >= 0 && size <= end - offset)
        {
            var data = header.Slice(offset, (int)size);
            if (id == DocTypeId)
            {
                return Encoding.Latin1.GetString(data.TrimEnd((byte)0));
            }

            offset += (int)size;
        }

        // The specification's default.
        return "matroska";
    }

    /// <summary>
    /// Tells whether the file is a video.
    /// </summary>
    /// <param name="content">The file, positioned at the start.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A video when any track is one, whatever its codec.</returns>
    public static async ValueTask<FormatInspection> InspectAsync(Stream content, CancellationToken cancellationToken)
        => await HasVideoTrackAsync(content, cancellationToken) switch
        {
            true => FormatInspection.Supported(MediaType.Video),
            false => FormatInspection.Rejected(new(MediaFormatIssues.NoVideoTrack)),
            null => FormatInspection.Rejected(new(MediaFormatIssues.DamagedFile, "no track list")),
        };

    private static async ValueTask<bool?> HasVideoTrackAsync(Stream content, CancellationToken cancellationToken)
    {
        // The bytes left of the track list, once inside it.
        long? left = null;
        var buffer = new byte[12];
        for (var count = 0; count < MaxElements && left is not <= 0; count++)
        {
            var headerSize = await ReadElementHeaderAsync(content, buffer, cancellationToken);
            var offset = 0;
            if (headerSize == 0 || !TryReadElement(buffer.AsSpan(0, headerSize), ref offset, out var id, out var size))
            {
                break;
            }

            left -= headerSize;
            if (id == SegmentId && left is null)
            {
                continue;
            }

            if (size == UnknownSize)
            {
                // Only the segment and its clusters may leave their size out, and finding the end of a cluster takes
                // reading it whole.
                break;
            }

            if (id == TracksId && left is null)
            {
                left = size;
                continue;
            }

            if (id == TrackEntryId && left is not null)
            {
                continue;
            }

            left -= size;
            if (id == TrackTypeId && left is not null && size is > 0 and <= 8)
            {
                if (!await TryReadExactlyAsync(content, buffer.AsMemory(0, (int)size), cancellationToken))
                {
                    break;
                }

                if (buffer[(int)size - 1] == VideoTrackType && !buffer.AsSpan(0, (int)size - 1).ContainsAnyExcept((byte)0))
                {
                    return true;
                }
            }
            else if (!await TrySkipAsync(content, size, cancellationToken))
            {
                break;
            }
        }

        return left is null ? null : false;
    }

    /// <summary>
    /// Reads the ID and the size of the next element into the buffer.
    /// </summary>
    /// <returns>The number of bytes read, or 0 at the end of the file or at a damaged element.</returns>
    private static async ValueTask<int> ReadElementHeaderAsync(Stream content, byte[] buffer, CancellationToken cancellationToken)
    {
        var length = 0;
        foreach (var maxLength in (int[])[4, 8])
        {
            if (!await TryReadExactlyAsync(content, buffer.AsMemory(length, 1), cancellationToken))
            {
                return 0;
            }

            var rest = VariableLength(buffer[length]) - 1;
            if (rest >= maxLength || !await TryReadExactlyAsync(content, buffer.AsMemory(length + 1, rest), cancellationToken))
            {
                return 0;
            }

            length += rest + 1;
        }

        return length;
    }

    /// <summary>
    /// Reads the ID and the size of the element at <paramref name="offset"/> and moves to its data.
    /// </summary>
    private static bool TryReadElement(ReadOnlySpan<byte> bytes, ref int offset, out uint id, out long size)
    {
        id = 0;
        size = 0;
        if (offset >= bytes.Length)
        {
            return false;
        }

        var idLength = VariableLength(bytes[offset]);
        if (idLength > 4 || offset + idLength >= bytes.Length)
        {
            return false;
        }

        foreach (var value in bytes.Slice(offset, idLength))
        {
            id = (id << 8) | value;
        }

        var sizeStart = offset + idLength;
        var sizeLength = VariableLength(bytes[sizeStart]);
        if (sizeLength > 8 || sizeStart + sizeLength > bytes.Length)
        {
            return false;
        }

        // The leading one bit marks the length and isn't part of the value; all value bits set means "unknown".
        foreach (var value in bytes.Slice(sizeStart, sizeLength))
        {
            size = (size << 8) | value;
        }

        var valueMask = (1L << (7 * sizeLength)) - 1;
        size &= valueMask;
        if (size == valueMask)
        {
            size = UnknownSize;
        }

        offset = sizeStart + sizeLength;
        return true;
    }

    /// <summary>
    /// The length of an ID or a size, told by the zero bits before the first one: 1 to 8, or 9 for a damaged byte.
    /// </summary>
    private static int VariableLength(byte first) => BitOperations.LeadingZeroCount((uint)first) - 24 + 1;
}
