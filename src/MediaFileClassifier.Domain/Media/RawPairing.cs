using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Media;

/// <summary>
/// The rules that pair a RAW file with the picture the camera or a converter saved next to it (E03-S08-T06): the same
/// folder and base name ignoring case, and no two different capture dates. The picture is the JPEG, or the HEIC when
/// there is no JPEG.
/// </summary>
public static class RawPairing
{
    /// <summary>The container format of a RAW file.</summary>
    public const string RawFormat = "raw";

    /// <summary>The container format of a JPEG.</summary>
    public const string JpegFormat = "jpeg";

    /// <summary>The container format of a HEIC or HEIF picture.</summary>
    public const string HeicFormat = "heic";

    /// <summary>
    /// How far the capture dates of a RAW file and its picture may differ. Both files of a shot carry the same date;
    /// the margin allows for programs that round it.
    /// </summary>
    public static readonly TimeSpan DateTolerance = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Finds the picture that stands for a RAW file.
    /// </summary>
    /// <param name="raw">The file to pair.</param>
    /// <param name="candidates">Files that may be its picture. Those that don't match are ignored.</param>
    /// <param name="current">The item it is paired with now, or <c>null</c>.</param>
    /// <returns>The main item, or <c>null</c> when the file stays an item of its own.</returns>
    /// <remarks>
    /// A new pair needs both files in the library, or both Missing: files deleted together may be noticed one after the
    /// other. An existing pair stays while the RAW file is Missing or Excluded, whatever the picture is, so a pair that was
    /// moved away or removed comes back as a pair. A picture that is gone while its RAW file is still there no longer hides
    /// it.
    /// </remarks>
    public static Id<MediaItem>? FindMain(PairingFile raw, IEnumerable<PairingFile> candidates, Id<MediaItem>? current)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(candidates);

        return raw.Format != RawFormat
            ? null
            : candidates
                .Where(candidate => IsPicture(candidate) && IsSameShot(raw, candidate) && CanPair(raw, candidate, current))
                .OrderBy(candidate => candidate.Format == JpegFormat ? 0 : 1)
                .ThenBy(candidate => string.Equals(candidate.Path.Extension, "jpg", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(candidate => candidate.Path.Value, StringComparer.Ordinal)
                .FirstOrDefault()?.Id;
    }

    private static bool IsPicture(PairingFile file) => file.Format is JpegFormat or HeicFormat;

    private static bool IsSameShot(PairingFile raw, PairingFile picture) =>
        string.Equals(Stem(raw.Path), Stem(picture.Path), StringComparison.OrdinalIgnoreCase)
        && (raw.CapturedAt is not { } first || picture.CapturedAt is not { } second || (first - second).Duration() <= DateTolerance);

    private static bool CanPair(PairingFile raw, PairingFile picture, Id<MediaItem>? current)
    {
        var isPictureThere = IsThere(picture.Status);
        return picture.Id == current
            ? isPictureThere || !IsThere(raw.Status)
            : (isPictureThere && IsThere(raw.Status)) || (picture.Status == MediaItemStatus.Missing && raw.Status == MediaItemStatus.Missing);
    }

    private static bool IsThere(MediaItemStatus status) => status is not (MediaItemStatus.Missing or MediaItemStatus.Excluded);

    // The path without its extension, so the directory counts too.
    private static string Stem(RelativePath path)
    {
        var dot = path.Value.LastIndexOf('.');
        return dot < 0 ? path.Value : path.Value[..dot];
    }
}
