using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Builds small RAW files with the structure cameras write, so no photos have to be committed (E03-S08-T05).
/// </summary>
internal static class RawSamples
{
    private const ushort Short = 3;
    private const ushort Long = 4;

    /// <summary>
    /// Makes a JPEG of the test pattern.
    /// </summary>
    public static byte[] Jpeg(int width, int height)
    {
        using var picture = TiffSamples.Pattern(width, height);
        using var data = picture.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    /// <summary>
    /// Nikon: the pictures are in subdirectories, next to the sensor data, whose size is slightly larger.
    /// </summary>
    public static byte[] Nef(byte[] preview, ushort orientation = 1, ushort sensorTag = 262, ushort sensorValue = 32803) => Tiff(new()
    {
        [262] = Shorts(2),
        [271] = "NIKON CORPORATION",
        [272] = "NIKON TEST",
        [274] = Shorts(orientation),
        [330] = new[]
        {
            Preview(Jpeg(160, 120)),
            new() { [256] = Longs(1208), [257] = Longs(808), [sensorTag] = Shorts(sensorValue) },
            Preview(preview),
        },
    });

    /// <summary>
    /// Canon CR2: the first directory's strip is the large JPEG, and the EXIF has the picture's size.
    /// </summary>
    public static byte[] Cr2(byte[] preview) => Tiff(
        new()
        {
            [271] = "Canon",
            [272] = "Canon TEST",
            [273] = preview,
            [274] = Shorts(1),
            [279] = Longs((uint)preview.Length),
            [34665] = new Dictionary<ushort, object> { [36867] = "2024:05:06 07:08:09", [40962] = Longs(6000), [40963] = Longs(4000) },
        },
        isCr2: true);

    /// <summary>
    /// Sony: the preview is much smaller than the picture.
    /// </summary>
    public static byte[] Arw(byte[] preview, ushort orientation = 1)
    {
        var main = Preview(preview);
        main[271] = "SONY";
        main[272] = "TEST-1";
        main[274] = Shorts(orientation);
        main[330] = new Dictionary<ushort, object>[] { new() { [256] = Longs(6048), [257] = Longs(4024), [262] = Shorts(32803) } };
        main[34665] = new Dictionary<ushort, object> { [40962] = Longs(6000), [40963] = Longs(4000) };
        return Tiff(main);
    }

    /// <summary>
    /// A DNG with a gray ramp as its sensor data, which SkiaSharp can render, and optionally an embedded JPEG.
    /// </summary>
    public static byte[] Dng(int width, int height, byte[]? preview = null, ushort orientation = 1, uint? claimedWidth = null)
        => Dng(width, height, preview is null ? [] : [Preview(preview)], orientation, claimedWidth);

    /// <summary>
    /// A DNG with a preview and a JPEG that isn't a picture of the scene, such as a depth map or a mask.
    /// </summary>
    public static byte[] DngWithMask(byte[] preview, byte[] mask, ushort maskPhotometric)
    {
        var other = Preview(mask);
        other[262] = Shorts(maskPhotometric);
        return Dng(96, 64, [Preview(preview), other], 1, null);
    }

    private static byte[] Dng(int width, int height, Dictionary<ushort, object>[] others, ushort orientation, uint? claimedWidth)
    {
        var pixels = new byte[width * height * 2];
        for (var i = 0; i < width * height; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i * 2), (ushort)(i % width * 65535 / width));
        }

        var main = new Dictionary<ushort, object>
        {
            [254] = Longs(0),
            [256] = Longs(claimedWidth ?? (uint)width),
            [257] = Longs((uint)height),
            [258] = Shorts(16),
            [259] = Shorts(1),
            [262] = Shorts(32803),
            [271] = "Test",
            [272] = "Phone",
            [273] = pixels,
            [274] = Shorts(orientation),
            [277] = Shorts(1),
            [278] = Longs((uint)height),
            [279] = Longs((uint)pixels.Length),
            [33421] = Shorts(2, 2),
            [33422] = new Raw(1, 4, [0, 1, 1, 2]),
            [36867] = "2024:05:06 07:08:09",
            [50706] = new Raw(1, 4, [1, 4, 0, 0]),
            [50708] = "Test Phone",
            [50717] = Longs(65535),
            [50721] = Rationals(10, 1, 0, 0, 0, 1, 0, 0, 0, 1),
            [50728] = Rationals(5, 1, 1, 1),
            [50778] = Shorts(21),
        };
        if (others.Length > 0)
        {
            main[330] = others;
        }

        return Tiff(main);
    }

    /// <summary>
    /// Fujifilm: a header of its own with the place of the JPEG and the size of the picture. The JPEG's EXIF has the orientation.
    /// </summary>
    public static byte[] Raf(byte[] preview, ushort orientation = 1)
    {
        var exif = Tiff(new() { [271] = "FUJIFILM", [272] = "X-TEST", [274] = Shorts(orientation) });
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE1, .. BigEndian16(exif.Length + 8), .. "Exif\0\0"u8, .. exif, .. preview[2..]];
        const int Start = 148;
        var file = new byte[Start];
        "FUJIFILMCCD-RAW 0201"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(84), Start);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(88), jpeg.Length);
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(92), Start + jpeg.Length);

        // Two tags: the sensor's size, then the picture's, each with the height first.
        return [.. file, .. jpeg, .. BigEndian32(2), 1, 0, 0, 4, .. BigEndian16(4170), .. BigEndian16(6384), 1, 0x11, 0, 4, .. BigEndian16(4160), .. BigEndian16(6240)];
    }

    /// <summary>
    /// Canon CR3: an ISO base media file whose first track is the full-size JPEG, and a box with a smaller one.
    /// </summary>
    public static byte[] Cr3(byte[]? full, byte[] small, ushort orientation = 1)
    {
        var camera = Tiff(new() { [256] = Longs(5472), [257] = Longs(3648), [271] = "Canon", [272] = "Canon EOS TEST", [274] = Shorts(orientation) });
        byte[] start = Box("ftyp", [.. "crx "u8, 0, 0, 0, 1, .. "crx isom"u8]);
        byte[] previewBox = Box("uuid", [.. Convert.FromHexString("eaf42b5e1c984b88b9fbb7dc406e4d16"), 0, 0, 0, 0, 0, 0, 0, 1, .. Box("PRVW", [.. new byte[12], .. BigEndian32(small.Length), .. small])]);

        // The offset of the JPEG depends on the size of the boxes before it, not on its own value.
        var movie = Movie(0);
        movie = Movie(start.Length + movie.Length + previewBox.Length + 8);
        return [.. start, .. movie, .. previewBox, .. Box("mdat", full ?? [0, 0, 0, 0])];

        byte[] Movie(int offset) => Box(
            "moov",
            [
                .. Box("uuid", [.. Convert.FromHexString("85c0b687820f11e08111f4ce462b6a48"), .. Box("CMT1", camera)]),
                .. Box("trak", Box("mdia", Box("minf", Box(
                    "stbl",
                    [
                        .. Box("stsz", [.. new byte[8], .. BigEndian32(1), .. BigEndian32(full?.Length ?? 4)]),
                        .. Box("co64", [.. new byte[4], .. BigEndian32(1), .. BigEndian32(0), .. BigEndian32(offset)]),
                    ])))),
            ]);
    }

    /// <summary>
    /// Makes the box of an ISO base media file.
    /// </summary>
    public static byte[] Box(string type, byte[] content) => [.. BigEndian32(content.Length + 8), .. Encoding.Latin1.GetBytes(type), .. content];

    private static Dictionary<ushort, object> Preview(byte[] jpeg) => new() { [259] = Shorts(6), [513] = jpeg, [514] = Longs((uint)jpeg.Length) };

    /// <summary>
    /// Writes a little-endian TIFF. A byte array becomes data the tag points to, a dictionary a directory.
    /// </summary>
    private static byte[] Tiff(Dictionary<ushort, object> main, bool isCr2 = false)
    {
        using var file = new MemoryStream();
        file.Write("II*\0"u8);
        file.Write([0, 0, 0, 0]);
        file.Write(isCr2 ? "CR\x02\0\0\0\0\0"u8 : []);
        var first = WriteDirectory(file, main);
        file.Position = 4;
        file.Write(LittleEndian32(first));
        return file.ToArray();
    }

    private static uint WriteDirectory(MemoryStream file, Dictionary<ushort, object> directory)
    {
        var entries = new List<byte>();
        foreach (var (tag, value) in directory.OrderBy(entry => entry.Key))
        {
            var raw = value switch
            {
                Raw known => known,
                string text => new(2, text.Length + 1, [.. Encoding.Latin1.GetBytes(text), 0]),
                byte[] data => new(Long, 1, LittleEndian32(Append(file, data))),
                Dictionary<ushort, object> inner => new(Long, 1, LittleEndian32(WriteDirectory(file, inner))),
                Dictionary<ushort, object>[] several => new(Long, several.Length, [.. several.SelectMany(inner => LittleEndian32(WriteDirectory(file, inner)))]),
                _ => throw new ArgumentException($"Tag {tag} has an unknown kind of value.", nameof(directory)),
            };
            var bytes = raw.Bytes.Length > 4 ? LittleEndian32(Append(file, raw.Bytes)) : [.. raw.Bytes, .. new byte[4 - raw.Bytes.Length]];
            entries.AddRange([(byte)tag, (byte)(tag >> 8), (byte)raw.Type, 0, .. LittleEndian32((uint)raw.Count), .. bytes]);
        }

        return Append(file, [(byte)directory.Count, 0, .. entries, 0, 0, 0, 0]);
    }

    private static uint Append(MemoryStream file, byte[] data)
    {
        file.Position = file.Length;
        if (file.Position % 2 != 0)
        {
            file.WriteByte(0);
        }

        var offset = (uint)file.Position;
        file.Write(data);
        return offset;
    }

    private static Raw Shorts(params ushort[] values) => new(Short, values.Length, [.. values.SelectMany(BitConverter.GetBytes)]);

    private static Raw Longs(params uint[] values) => new(Long, values.Length, [.. values.SelectMany(LittleEndian32)]);

    private static Raw Rationals(ushort type, params int[] values) => new(type, values.Length, [.. values.SelectMany(value => (byte[])[.. LittleEndian32((uint)value), 1, 0, 0, 0])]);

    private static byte[] LittleEndian32(uint value) => BitConverter.GetBytes(value);

    private static byte[] BigEndian32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] BigEndian16(int value) => [(byte)(value >> 8), (byte)value];

    private sealed record Raw(ushort Type, int Count, byte[] Bytes);
}
