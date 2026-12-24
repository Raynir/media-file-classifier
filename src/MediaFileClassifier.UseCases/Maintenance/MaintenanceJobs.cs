using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.UseCases.Maintenance;

/// <summary>
/// Job and stage keys of the library maintenance actions (E02-S06).
/// </summary>
public static class MaintenanceJobs
{
    /// <summary>
    /// The job type of Regenerate thumbnails.
    /// </summary>
    public const string ThumbnailsJob = "thumbnails";

    /// <summary>
    /// The stage that makes one item's missing or outdated thumbnails.
    /// </summary>
    public const string ThumbnailsStage = "thumbnails.regenerate";

    /// <summary>
    /// The payload of a <see cref="ThumbnailsStage"/> work item that remakes the thumbnails even when they look current,
    /// for "Regenerate all thumbnails".
    /// </summary>
    public const string ForcePayload = "all";

    /// <summary>
    /// The job type of redoing the videos that were imported while FFmpeg was missing (MFC-1157).
    /// </summary>
    public const string VideoRedoJob = "video.redo";

    /// <summary>
    /// The stage that redoes one such video's thumbnail and technical metadata, then queues its analysis.
    /// </summary>
    public const string VideoRedoStage = "video.redo.item";

    /// <summary>
    /// The job type of redoing the pictures that were imported while their decoder was missing (E03-S08).
    /// </summary>
    public const string PictureRedoJob = "picture.redo";

    /// <summary>
    /// The stage that redoes one such picture's thumbnail, technical metadata and perceptual hash, then queues its analysis.
    /// </summary>
    public const string PictureRedoStage = "picture.redo.item";

    /// <summary>
    /// Tells whether an item has thumbnails to keep: it's imported and its file is still in the library's folders.
    /// Discovered items get theirs from the import, and missing or excluded ones show none.
    /// </summary>
    /// <param name="status">The item's status.</param>
    /// <returns>Whether the item's thumbnails are regenerated.</returns>
    public static bool HasThumbnails(MediaItemStatus status) =>
        status is MediaItemStatus.Pending or MediaItemStatus.Indexed or MediaItemStatus.Error;
}
