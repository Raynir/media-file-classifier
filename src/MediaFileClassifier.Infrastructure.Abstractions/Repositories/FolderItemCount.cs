using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// How many items of a folder have a status.
/// </summary>
/// <param name="FolderId">The folder.</param>
/// <param name="Status">The status.</param>
/// <param name="Count">The number of items, one per file.</param>
public sealed record FolderItemCount(Id<IndexedFolder> FolderId, MediaItemStatus Status, int Count)
{
    /// <summary>
    /// Gets how many of them are hidden behind the main item of their pair (E03-S08-T06), so the app shows
    /// <see cref="Count"/> less this number.
    /// </summary>
    public int Hidden { get; init; }
}
