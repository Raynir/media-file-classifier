using System.Buffers.Binary;
using System.Text;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Builds HEIF containers without coded pixels, for the parts that only read the structure.
/// </summary>
internal static class HeifSamples
{
    public static byte[] FileType(string major, params string[] compatible)
        => Box("ftyp", [.. Encoding.ASCII.GetBytes(major), 0, 0, 0, 0, .. compatible.SelectMany(Encoding.ASCII.GetBytes)]);

    /// <summary>
    /// Builds a file whose main picture, item 2, has the given properties. Item 1 is a thumbnail of 10x10 pixels.
    /// </summary>
    public static byte[] File(string major, params byte[][] properties)
        => [.. FileType(major, "mif1", major), .. Meta(properties, 1)];

    /// <summary>
    /// Builds a HEIC that lists the main picture's properties again and again, as a crafted file could.
    /// </summary>
    public static byte[] RepeatedEntry(int times, params byte[][] properties)
        => [.. FileType("heic", "mif1", "heic"), .. Meta(properties, times)];

    public static byte[] Size(uint width, uint height) => Box("ispe", [0, 0, 0, 0, .. Number(width), .. Number(height)]);

    public static byte[] Rotation(byte quarterTurns) => Box("irot", [quarterTurns]);

    public static byte[] Crop(uint width, uint height)
        => Box("clap", [.. Number(width), .. Number(1), .. Number(height), .. Number(1), .. Number(0), .. Number(1), .. Number(0), .. Number(1)]);

    private static byte[] Meta(byte[][] properties, int times)
    {
        byte[] mainPicture = [0, 2, (byte)properties.Length, .. Enumerable.Range(2, properties.Length).Select(index => (byte)(0x80 | index))];
        byte[] associations =
        [
            0, 0, 0, 0, .. Number((uint)times + 1),
            0, 1, 1, 1,
            .. Enumerable.Repeat(mainPicture, times).SelectMany(entry => entry),
        ];
        return Box(
            "meta",
            [
                0, 0, 0, 0,
                .. Box("pitm", [0, 0, 0, 0, 0, 2]),
                .. Box("iprp", [.. Box("ipco", [.. Size(10, 10), .. properties.SelectMany(property => property)]), .. Box("ipma", associations)]),
            ]);
    }

    private static byte[] Box(string type, byte[] payload) => [.. Number((uint)payload.Length + 8), .. Encoding.ASCII.GetBytes(type), .. payload];

    private static byte[] Number(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}
