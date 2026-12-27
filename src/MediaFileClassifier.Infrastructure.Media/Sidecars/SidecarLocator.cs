using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

namespace MediaFileClassifier.Infrastructure.Media.Sidecars;

/// <summary>
/// Finds sidecars in both naming forms (D042): <c>photo.jpg.xmp</c>, as darktable and digiKam write it, and
/// <c>photo.xmp</c>, as Lightroom does.
/// </summary>
public sealed class SidecarLocator : ISidecarLocator
{
    private const string Extension = ".xmp";

    // Hidden and system files count too: any of them may own the shared sidecar.
    private static readonly EnumerationOptions SiblingOptions = new()
    {
        AttributesToSkip = FileAttributes.None,
        IgnoreInaccessible = false,
        MatchCasing = MatchCasing.CaseInsensitive,
    };

    /// <inheritdoc />
    public SidecarLocation Locate(string mediaPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);

        var fullNameForm = mediaPath + Extension;
        if (File.Exists(fullNameForm))
        {
            return new SidecarLocation(fullNameForm, fullNameForm);
        }

        var baseNameForm = Path.ChangeExtension(mediaPath, Extension);
        if (!File.Exists(baseNameForm))
        {
            return new SidecarLocation(null, fullNameForm);
        }

        return new SidecarLocation(baseNameForm, IsShared(mediaPath) ? fullNameForm : baseNameForm);
    }

    // Any other file with the same base name counts, not only the formats the app reads: photo.xmp next to photo.jpg and
    // photo.orf most likely describes the RAW file, whether or not the app supports it.
    private static bool IsShared(string mediaPath)
    {
        var fileName = Path.GetFileName(mediaPath);
        var baseName = Path.GetFileNameWithoutExtension(mediaPath);
        var folder = Path.GetDirectoryName(Path.GetFullPath(mediaPath))!;
        if (File.Exists(Path.Combine(folder, baseName)))
        {
            // For photo.jpg.png, photo.jpg.xmp is the sidecar of photo.jpg.
            return true;
        }

        try
        {
            return Directory.EnumerateFiles(folder, baseName + ".*", SiblingOptions)
                .Select(path => Path.GetFileName(path))
                .Any(name => string.Equals(Path.GetFileNameWithoutExtension(name), baseName, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(Path.GetExtension(name), Extension, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder can't be listed, so nothing proves that the sidecar is this file's alone.
            _ = ex;
            return true;
        }
    }
}
