using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Media;

/// <summary>
/// What <see cref="RawPairing"/> needs to know about a file. All files compared with each other are in the same indexed
/// folder.
/// </summary>
/// <param name="Id">The item.</param>
/// <param name="Path">Its path in the indexed folder.</param>
/// <param name="Format">Its container format, read from the content.</param>
/// <param name="Status">The item's status.</param>
/// <param name="CapturedAt">The capture date the camera stored, as wall-clock time, or <c>null</c> when the file has none.</param>
public sealed record PairingFile(Id<MediaItem> Id, RelativePath Path, string? Format, MediaItemStatus Status, DateTime? CapturedAt);
