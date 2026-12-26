using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Media;

/// <summary>
/// Links two items that are one shot, e.g. a RAW file and its JPEG (E03-S08-T06). The main item stands for both: it is
/// shown, searched and analyzed, and holds the user's metadata. The other item is hidden from lists, counts and searches,
/// but keeps following its own file.
/// </summary>
/// <param name="ItemId">The hidden item. It has one main item at most.</param>
/// <param name="MainItemId">The shown item. It can have several hidden items.</param>
/// <param name="PairedAt">When they were paired.</param>
public sealed record ItemPair(Id<MediaItem> ItemId, Id<MediaItem> MainItemId, DateTimeOffset PairedAt);
