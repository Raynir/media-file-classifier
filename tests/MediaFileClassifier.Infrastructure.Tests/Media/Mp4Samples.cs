using System.Buffers.Binary;
using System.Text;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Builds small MP4 and QuickTime files box by box.
/// </summary>
internal static class Mp4Samples
{
    /// <summary>
    /// Makes an <c>ftyp</c> box with a major brand.
    /// </summary>
    public static byte[] FileType(string majorBrand)
        => Box("ftyp", [.. Encoding.ASCII.GetBytes(majorBrand), 0, 0, 2, 0, .. "isommp41"u8]);

    /// <summary>
    /// Makes a <c>moov</c> box with the tracks or other boxes given.
    /// </summary>
    public static byte[] Movie(params byte[][] tracks) => Box("moov", Concat([Box("mvhd", new byte[100]), .. tracks]));

    /// <summary>
    /// Makes a <c>trak</c> box.
    /// </summary>
    public static byte[] Track(string handlerType, string sampleFormat)
    {
        byte[] handler = [0, 0, 0, 0, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(handlerType), .. new byte[13]];
        byte[] sampleDescription = [0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 16, .. Encoding.ASCII.GetBytes(sampleFormat), 0, 0, 0, 0, 0, 0, 0, 1];
        var sampleTable = Box("stbl", Box("stsd", sampleDescription));
        var media = Box("mdia", Concat(Box("mdhd", new byte[24]), Box("hdlr", handler), Box("minf", sampleTable)));
        return Box("trak", Concat(Box("tkhd", new byte[84]), media));
    }

    /// <summary>
    /// Makes a box.
    /// </summary>
    public static byte[] Box(string type, byte[] payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        payload.CopyTo(box, 8);
        return box;
    }

    /// <summary>
    /// Joins the parts.
    /// </summary>
    public static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(part => part)];
}
