using System.Xml;
using System.Xml.Linq;

namespace MediaFileClassifier.Infrastructure.Media.Sidecars;

/// <summary>
/// Opens sidecar files for <see cref="XmpSidecarWriter"/> and <see cref="XmpSidecarReader"/>.
/// </summary>
internal static class SidecarFile
{
    /// <summary>
    /// How deep the elements of a sidecar may nest. Real ones stay under 20; copying a tree of 10,000 levels overflows the
    /// stack, which would close the app.
    /// </summary>
    public const int MaxDepth = 256;

    // Win32 errors in the low word of an IOException's HResult.
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    public static byte[] ReadAll(string path)
    {
        // Readers and a rename are fine meanwhile; a program that is writing the file is not.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        return content;
    }

    public static XDocument Parse(byte[] content)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using (var depthReader = XmlReader.Create(new MemoryStream(content, writable: false), settings))
        {
            while (depthReader.Read())
            {
                if (depthReader.Depth > MaxDepth)
                {
                    throw new InvalidDataException($"The sidecar nests elements more than {MaxDepth} levels deep.");
                }
            }
        }

        using var reader = XmlReader.Create(new MemoryStream(content, writable: false), settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    // The "exists" errors: another tool created the sidecar just before the rename.
    public static bool IsInUse(IOException exception) =>
        OperatingSystem.IsWindows()
        && (exception.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation or ErrorFileExists or ErrorAlreadyExists;

    // Windows reports "access denied", not a sharing violation, for a rename over a file that is open elsewhere.
    public static bool IsOpenElsewhere(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException ex)
        {
            return IsInUse(ex);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
