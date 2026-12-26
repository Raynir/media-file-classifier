using System.Buffers.Binary;
using static MediaFileClassifier.Infrastructure.Media.Formats.StreamReading;

namespace MediaFileClassifier.Infrastructure.Media.Formats;

/// <summary>
/// Reads the stream types of an AVI file from its header list (<c>hdrl</c>), which comes before the media data. Nothing
/// is allocated by a size from the file.
/// </summary>
internal static class AviStructure
{
    /// <summary>
    /// The most chunks read in search of a video stream. Real headers have a few dozen.
    /// </summary>
    private const int MaxChunks = 100_000;

    /// <summary>
    /// Looks for a video stream.
    /// </summary>
    /// <param name="content">The file, positioned at the start.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether there is one, or <see langword="null"/> when the file has no stream headers.</returns>
    public static async ValueTask<bool?> HasVideoStreamAsync(Stream content, CancellationToken cancellationToken)
    {
        bool? found = null;
        var header = new byte[12];

        // RIFF, the size and "AVI "; then chunks of a type, a little-endian size and the data, padded to an even length.
        if (!await TryReadExactlyAsync(content, header, cancellationToken))
        {
            return null;
        }

        for (var count = 0; count < MaxChunks && await TryReadExactlyAsync(content, header.AsMemory(0, 8), cancellationToken); count++)
        {
            var isList = header.AsSpan(0, 4).SequenceEqual("LIST"u8);
            var isStreamHeader = header.AsSpan(0, 4).SequenceEqual("strh"u8);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
            size += size % 2;
            if ((isList || isStreamHeader) && size >= 4)
            {
                if (!await TryReadExactlyAsync(content, header.AsMemory(8, 4), cancellationToken))
                {
                    break;
                }

                size -= 4;
                var type = header.AsSpan(8, 4);
                if (isStreamHeader)
                {
                    // iavs is a DV stream with the video and the audio interleaved.
                    if (type.SequenceEqual("vids"u8) || type.SequenceEqual("iavs"u8))
                    {
                        return true;
                    }

                    found = false;
                }
                else if (type.SequenceEqual("movi"u8))
                {
                    break;
                }
                else if (type.SequenceEqual("hdrl"u8) || type.SequenceEqual("strl"u8))
                {
                    // Step into the list: its first chunk comes next.
                    continue;
                }
            }

            if (!await TrySkipAsync(content, size, cancellationToken))
            {
                break;
            }
        }

        return found;
    }
}
