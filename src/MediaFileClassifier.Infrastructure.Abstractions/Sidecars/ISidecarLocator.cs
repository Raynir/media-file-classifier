namespace MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

/// <summary>
/// Finds the XMP sidecar of a media file (E07-S10-T02, D042).
/// </summary>
public interface ISidecarLocator
{
    /// <summary>
    /// Looks for <c>photo.jpg.xmp</c>, then <c>photo.xmp</c>, next to the media file. Neither file is opened.
    /// </summary>
    /// <param name="mediaPath">Full path of the media file, which doesn't have to exist.</param>
    /// <returns>Where to read the metadata from, and where to write it.</returns>
    SidecarLocation Locate(string mediaPath);
}
