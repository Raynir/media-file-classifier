using System.Buffers.Binary;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Infrastructure.Media.Images;

/// <summary>
/// What a camera's RAW file says about its picture, read without decoding anything: CR2, NEF, ARW and DNG are TIFF
/// structures, CR3 is an ISO base media file, and RAF has its own header.
/// </summary>
/// <param name="Width">Width of the picture the camera took, as stored. 0 when unknown.</param>
/// <param name="Height">Height of the picture the camera took, as stored. 0 when unknown.</param>
/// <param name="Orientation">How to turn the picture.</param>
/// <param name="Preview">The largest embedded JPEG, or <see langword="null"/> without one.</param>
internal sealed record RawFile(int Width, int Height, ImageOrientation Orientation, RawPreview? Preview)
{
    private const ushort Make = 271;
    private const ushort Orient = 274;
    private const ushort Compression = 259;
    private const ushort NikonCompression = 34713;
    private const ushort Photometric = 262;
    private const ushort ColorFilterArray = 32803;
    private const ushort LinearRaw = 34892;
    private const ushort SubDirectories = 330;
    private const ushort ExifDirectory = 34665;
    private const ushort DngVersion = 50706;
    private const ushort DefaultCropSize = 50720;
    private const ushort SonyPrivateData = 50740;

    // Cameras have a handful of directories, and a DNG with several previews a few more.
    private const int MaxDirectories = 64;

    // Cameras have about 40 boxes around the pictures.
    private const int MaxBoxes = 1024;

    // No camera writes a larger one, so a longer one is damage.
    private const int MaxPreviewBytes = 256 * 1024 * 1024;

    /// <summary>
    /// Gets a value indicating whether the file is a DNG, the one RAW format SkiaSharp can render.
    /// </summary>
    public bool IsDng { get; private init; }

    /// <summary>
    /// Gets the most pixels any picture or tile of a TIFF-based file claims to have.
    /// </summary>
    public long LargestPixels { get; private init; }

    /// <summary>
    /// Checks whether the leading bytes can be those of a RAW file. Many RAW files start like any other TIFF, so only
    /// <see cref="TryRead"/> knows.
    /// </summary>
    /// <param name="header">The first bytes of the file, at least 16.</param>
    /// <returns>Whether the file may be RAW.</returns>
    public static bool IsCandidate(ReadOnlySpan<byte> header)
        => header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8) || IsRaf(header) || IsCr3(header);

    /// <summary>
    /// Checks for the signature of a CR3 file, which shares its container with MP4 video.
    /// </summary>
    /// <param name="header">The first bytes of the file.</param>
    /// <returns>Whether the file is a CR3.</returns>
    public static bool IsCr3(ReadOnlySpan<byte> header) => header.Length >= 12 && header[4..12].SequenceEqual("ftypcrx "u8);

    /// <summary>
    /// Reads a RAW file. Damaged parts count as missing.
    /// </summary>
    /// <param name="content">The seekable file. Its position changes.</param>
    /// <returns>The file, or <see langword="null"/> when it isn't RAW.</returns>
    public static RawFile? TryRead(Stream content)
    {
        var window = new StreamWindow(content);
        Span<byte> header = stackalloc byte[16];
        if (!window.TryRead(0, header))
        {
            return null;
        }

        return IsRaf(header) ? ReadRaf(window)
            : IsCr3(header) ? ReadCr3(window)
            : ReadTiff(window, isCr2: header[8..10].SequenceEqual("CR"u8));
    }

    private static bool IsRaf(ReadOnlySpan<byte> header) => header.StartsWith("FUJIFILMCCD-RAW"u8);

    private static RawFile? ReadTiff(StreamWindow content, bool isCr2)
    {
        if (TiffEntries.Open(content, 0, out var first) is not { } tiff || tiff.ReadDirectory(first) is not { } main)
        {
            return null;
        }

        var directories = ReadDirectories(tiff, first);
        var isDng = main.Has(DngVersion);
        if (!isDng
            && !isCr2
            && !directories.Any(directory => directory.Number(Photometric) is ColorFilterArray or LinearRaw || directory.Number(Compression) == NikonCompression)

            // The first Sony cameras describe their sensor data in a block of their own only.
            && !(main.TextStartsWith(Make, "SONY") && main.Has(SonyPrivateData)))
        {
            return null;
        }

        RawPreview? preview = null;
        (int Width, int Height) largest = default;
        (int Width, int Height)? crop = null;
        long largestPixels = 0;
        foreach (var directory in directories)
        {
            if (ToSize(directory.Number(256), directory.Number(257)) is { } size)
            {
                if (Area(size) > Area(largest))
                {
                    largest = size;
                    crop = ToSize(directory.Number(DefaultCropSize), directory.Number(DefaultCropSize, 1));
                }
            }

            largestPixels = Math.Max(largestPixels, ClaimedPixels(directory, 256, 257));
            largestPixels = Math.Max(largestPixels, ClaimedPixels(directory, 322, 323));

            // Only gray, RGB and YCbCr pictures: a phone's DNG can also hold a larger depth map or mask as a JPEG.
            if (directory.Number(Photometric) is not (null or 1 or 2 or 6))
            {
                continue;
            }

            // The JPEG is in tags of its own, or the directory's picture is stored as one JPEG strip.
            preview = Larger(preview, ReadPreview(content, directory.Number(513), directory.Number(514)));
            if (directory.Count(273) == 1)
            {
                preview = Larger(preview, ReadPreview(content, directory.Number(273), directory.Number(279)));
            }
        }

        var exif = main.Number(ExifDirectory) is { } offset ? tiff.ReadDirectory(offset) : null;
        var picture = crop ?? ToSize(exif?.Number(40962), exif?.Number(40963));
        return Create(picture, largest, ToOrientation(main), preview) with { IsDng = isDng, LargestPixels = largestPixels };
    }

    private static List<TiffEntries.Directory> ReadDirectories(TiffEntries tiff, uint first)
    {
        var result = new List<TiffEntries.Directory>();
        var seen = new HashSet<uint>();
        var waiting = new Queue<uint>([first]);
        while (seen.Count < MaxDirectories && waiting.TryDequeue(out var offset))
        {
            if (!seen.Add(offset) || tiff.ReadDirectory(offset) is not { } directory)
            {
                continue;
            }

            result.Add(directory);
            waiting.Enqueue(directory.Next);
            for (uint i = 0; i < Math.Min(directory.Count(SubDirectories), MaxDirectories); i++)
            {
                waiting.Enqueue(directory.Number(SubDirectories, i) ?? 0);
            }
        }

        return result;
    }

    /// <summary>
    /// Reads Fujifilm's header: where the JPEG is, and a list of tags that has the picture's size.
    /// </summary>
    private static RawFile ReadRaf(StreamWindow content)
    {
        Span<byte> pointers = stackalloc byte[12];
        if (!content.TryRead(84, pointers))
        {
            return new(0, 0, ImageOrientation.Normal, null);
        }

        var offset = BinaryPrimitives.ReadUInt32BigEndian(pointers);
        var length = BinaryPrimitives.ReadUInt32BigEndian(pointers[4..]);
        var main = JpegSegments.FindExif(content, offset, length) is { } start && TiffEntries.Open(content, start, out var first) is { } exif
            ? exif.ReadDirectory(first)
            : null;
        return Create(
            ReadRafSize(content, BinaryPrimitives.ReadUInt32BigEndian(pointers[8..])),
            default,
            ToOrientation(main),
            ReadPreview(content, offset, length));
    }

    private static (int Width, int Height)? ReadRafSize(StreamWindow content, long offset)
    {
        const int MaxTags = 256;
        const ushort CroppedSize = 0x0111;
        Span<byte> tag = stackalloc byte[4];
        if (!content.TryRead(offset, tag))
        {
            return null;
        }

        var count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(tag), MaxTags);
        offset += 4;
        for (var i = 0; i < count && content.TryRead(offset, tag); i++)
        {
            var isSize = BinaryPrimitives.ReadUInt16BigEndian(tag) == CroppedSize;
            var size = BinaryPrimitives.ReadUInt16BigEndian(tag[2..]);
            if (isSize)
            {
                return size == 4 && content.TryRead(offset + 4, tag)
                    ? ToSize(BinaryPrimitives.ReadUInt16BigEndian(tag[2..]), BinaryPrimitives.ReadUInt16BigEndian(tag))
                    : null;
            }

            offset += 4 + size;
        }

        return null;
    }

    /// <summary>
    /// Reads a CR3. Its <c>moov</c> box has the camera's metadata and one track per picture, where the full-size JPEG
    /// is the only sample of the first track. A smaller JPEG has a box of its own.
    /// </summary>
    private static RawFile ReadCr3(StreamWindow content)
    {
        var boxes = MaxBoxes;
        RawPreview? preview = null;
        TiffEntries.Directory? main = null;
        Span<byte> length = stackalloc byte[4];
        foreach (var box in ReadBoxes(content, 0, content.Length, ref boxes))
        {
            if (box.Type == "uuid" && IsBox(content, box, "eaf42b5e1c984b88b9fbb7dc406e4d16"))
            {
                foreach (var inner in ReadBoxes(content, box.Start + 24, box.End, ref boxes).Where(inner => inner.Type == "PRVW"))
                {
                    preview = content.TryRead(inner.Start + 12, length)
                        ? Larger(preview, ReadPreview(content, inner.Start + 16, BinaryPrimitives.ReadUInt32BigEndian(length)))
                        : preview;
                }
            }

            if (box.Type != "moov")
            {
                continue;
            }

            foreach (var inner in ReadBoxes(content, box.Start, box.End, ref boxes))
            {
                if (inner.Type == "trak")
                {
                    preview = Larger(preview, ReadTrack(content, inner, ref boxes));
                }
                else if (inner.Type == "uuid" && IsBox(content, inner, "85c0b687820f11e08111f4ce462b6a48"))
                {
                    var camera = ReadBoxes(content, inner.Start + 16, inner.End, ref boxes).FirstOrDefault(entry => entry.Type == "CMT1");
                    main ??= camera.Type is not null && TiffEntries.Open(content, camera.Start, out var first) is { } tiff
                        ? tiff.ReadDirectory(first)
                        : null;
                }
            }
        }

        return Create(ToSize(main?.Number(256), main?.Number(257)), default, ToOrientation(main), preview);
    }

    private static RawPreview? ReadTrack(StreamWindow content, Box track, ref int boxes)
    {
        foreach (var name in (string[])["mdia", "minf", "stbl"])
        {
            track = ReadBoxes(content, track.Start, track.End, ref boxes).FirstOrDefault(box => box.Type == name);
            if (track.Type is null)
            {
                return null;
            }
        }

        long? offset = null;
        long? length = null;
        Span<byte> value = stackalloc byte[8];
        foreach (var box in ReadBoxes(content, track.Start, track.End, ref boxes))
        {
            switch (box.Type)
            {
                // Version and flags, one size for all samples or 0, the number of samples, then each one's size.
                case "stsz" when content.TryRead(box.Start + 4, value):
                    length = BinaryPrimitives.ReadUInt32BigEndian(value);
                    if (length == 0 && content.TryRead(box.Start + 12, value[..4]))
                    {
                        length = BinaryPrimitives.ReadUInt32BigEndian(value);
                    }

                    break;

                // Version and flags, the number of chunks, then each one's offset.
                case "co64" when content.TryRead(box.Start + 8, value):
                    offset = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(value), long.MaxValue);
                    break;
                case "stco" when content.TryRead(box.Start + 8, value[..4]):
                    offset = BinaryPrimitives.ReadUInt32BigEndian(value);
                    break;
            }
        }

        return ReadPreview(content, offset, length);
    }

    private static List<Box> ReadBoxes(StreamWindow content, long start, long end, ref int remaining)
    {
        var result = new List<Box>();
        Span<byte> header = stackalloc byte[16];
        while (remaining-- > 0 && end - start >= 8 && content.TryRead(start, header[..8]))
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerSize = 8;
            if (size == 1)
            {
                if (!content.TryRead(start, header))
                {
                    break;
                }

                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(header[8..]), long.MaxValue);
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - start;
            }

            if (size < headerSize || size > end - start)
            {
                break;
            }

            result.Add(new(System.Text.Encoding.Latin1.GetString(header[4..8]), start + headerSize, start + size));
            start += size;
        }

        return result;
    }

    private static bool IsBox(StreamWindow content, Box box, string id)
    {
        Span<byte> value = stackalloc byte[16];
        return box.End - box.Start >= value.Length && content.TryRead(box.Start, value) && value.SequenceEqual(Convert.FromHexString(id));
    }

    private static RawPreview? ReadPreview(StreamWindow content, long? offset, long? length)
        => offset is > 0 and var start
            && length is > 0 and <= MaxPreviewBytes and var bytes
            && JpegSegments.ReadSize(content, start, bytes) is var (width, height)
                ? new(start, (int)bytes, width, height)
                : null;

    private static RawPreview? Larger(RawPreview? first, RawPreview? second)
        => first is null || (second is not null && Area((second.Width, second.Height)) > Area((first.Width, first.Height))) ? second : first;

    private static RawFile Create((int Width, int Height)? picture, (int Width, int Height) sensor, ImageOrientation orientation, RawPreview? preview)
    {
        var size = picture ?? sensor;
        if (preview is not null)
        {
            // Without a stated size only the sensor's is known, with a few unused pixels at the edges that the
            // camera's own JPEG leaves out.
            if (size == default || (picture is null && Math.Max(preview.Width, preview.Height) >= Math.Max(size.Width, size.Height) * 0.98))
            {
                size = (preview.Width, preview.Height);
            }
            else if (preview.Width != preview.Height && (preview.Width > preview.Height) != (size.Width > size.Height))
            {
                // Some programs turn the preview, not the sensor data. The preview is what the user sees.
                size = (size.Height, size.Width);
            }
        }

        return new(size.Width, size.Height, orientation, preview);
    }

    private static ImageOrientation ToOrientation(TiffEntries.Directory? main)
        => main?.Number(Orient) is { } value && Enum.IsDefined((ImageOrientation)(int)value) ? (ImageOrientation)(int)value : ImageOrientation.Normal;

    private static (int Width, int Height)? ToSize(uint? width, uint? height)
        => width is > 0 and <= 1_000_000 && height is > 0 and <= 1_000_000 ? ((int)width, (int)height) : null;

    private static long ClaimedPixels(TiffEntries.Directory directory, ushort width, ushort height)
        => (long)Math.Min((ulong)directory.LargestClaim(width) * directory.LargestClaim(height), long.MaxValue);

    private static long Area((int Width, int Height) size) => (long)size.Width * size.Height;

    /// <summary>
    /// A box of an ISO base media file.
    /// </summary>
    /// <param name="Type">Its type.</param>
    /// <param name="Start">Where its content starts.</param>
    /// <param name="End">Where it ends.</param>
    private readonly record struct Box(string Type, long Start, long End);
}
