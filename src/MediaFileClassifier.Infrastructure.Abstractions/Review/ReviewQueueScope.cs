using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Infrastructure.Abstractions.Review;

/// <summary>
/// Which items the review queue covers (E08-S01). The queue is always the queued items (see <see cref="IReviewQueue"/>)
/// within the scope. A collection scope comes with collections (E11-S02).
/// </summary>
public abstract record ReviewQueueScope
{
    private protected ReviewQueueScope()
    {
    }

    /// <summary>
    /// Gets the whole library, the default.
    /// </summary>
    public static ReviewQueueScope Library { get; } = new LibraryScope();

    /// <summary>
    /// Gets the items with a new AI suggestion pending: a flagged user field value, a tag suggestion or a staged run (D020,
    /// E08-S06). Unlike the other scopes it includes reviewed items (DNEW-5).
    /// </summary>
    public static ReviewQueueScope WithSuggestions { get; } = new WithSuggestionsScope();

    /// <summary>
    /// Gets the items with a staged run (E08-S06-T04): the part of <see cref="WithSuggestions"/> that Approve all and
    /// Discard all act on. Like it, it includes reviewed items.
    /// </summary>
    public static ReviewQueueScope Staged { get; } = new WithSuggestionsScope(StagedOnly: true);

    /// <summary>
    /// Creates the scope of an indexed folder with everything inside it, or of one of its subfolders.
    /// </summary>
    /// <param name="folderId">The indexed folder.</param>
    /// <param name="subfolder">The subfolder, with <c>/</c> separators; <c>null</c> or empty for the whole folder.
    /// Folder names ignore case, like the browser's (D310).</param>
    /// <returns>The scope.</returns>
    public static ReviewQueueScope Folder(Id<IndexedFolder> folderId, string? subfolder = null) => new FolderScope(folderId, subfolder);

    /// <summary>
    /// Creates the scope of chosen items, such as the current search results.
    /// </summary>
    /// <param name="itemIds">The items. Any number; they are passed as one parameter.</param>
    /// <returns>The scope.</returns>
    public static ReviewQueueScope Items(IReadOnlyCollection<Id<MediaItem>> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        return new ItemsScope(itemIds);
    }

    /// <summary>
    /// Every item of the library.
    /// </summary>
    public sealed record LibraryScope : ReviewQueueScope;

    /// <summary>
    /// Items with a pending AI suggestion.
    /// </summary>
    /// <param name="StagedOnly">Whether only the items with a staged run are covered.</param>
    public sealed record WithSuggestionsScope(bool StagedOnly = false) : ReviewQueueScope;

    /// <summary>
    /// An indexed folder with its subfolders, or one subfolder.
    /// </summary>
    /// <param name="FolderId">The indexed folder.</param>
    /// <param name="Subfolder">The subfolder, or <c>null</c> or empty for the whole folder.</param>
    public sealed record FolderScope(Id<IndexedFolder> FolderId, string? Subfolder) : ReviewQueueScope;

    /// <summary>
    /// Items chosen by ID.
    /// </summary>
    /// <param name="ItemIds">The items.</param>
    public sealed record ItemsScope(IReadOnlyCollection<Id<MediaItem>> ItemIds) : ReviewQueueScope;
}
