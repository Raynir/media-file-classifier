using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// Stores the renames, merges and deletes of tags in the whole library (E07-S05-T02), and finds the items they change.
/// </summary>
public interface ITagOperationRepository
{
    /// <summary>
    /// Gets the operations, newest first.
    /// </summary>
    /// <param name="offset">How many to skip.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The operations.</returns>
    Task<IReadOnlyList<TagOperation>> GetAsync(int offset, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the operations that run or wait (<see cref="TagOperation.IsActive"/>), in the order they run.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The operations.</returns>
    Task<IReadOnlyList<TagOperation>> GetActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets an operation.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The operation, or <see langword="null"/>.</returns>
    Task<TagOperation?> FindAsync(Id<MetadataOperation> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds an operation.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it's stored.</returns>
    Task AddAsync(TagOperation operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes an operation, and the tag rules with it, in one write.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="change">Gets the stored operation and rules, and returns the new ones, or <see langword="null"/> to
    /// change nothing. It runs on the writer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The changed operation; <see langword="null"/> if there is none or nothing was to change.</returns>
    Task<TagOperation?> UpdateAsync(
        Id<MetadataOperation> id,
        Func<TagOperation, TagRuleSet, (TagOperation Operation, TagRuleSet Rules)?> change,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an operation that never started.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it was deleted.</returns>
    Task<bool> RemoveNewAsync(Id<MetadataOperation> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the items an operation still has to change: every item that stores one of its tags in any layer or run. A
    /// rename or merge leaves out an item that rejected the tag.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, each with whether it shows the tag now.</returns>
    Task<IReadOnlyList<TagOperationItem>> GetItemsAsync(TagOperation operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the other-language form that was written for a tag, the most frequent one.
    /// </summary>
    /// <param name="tag">The tag.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The form, or <see langword="null"/> if none was written.</returns>
    Task<string?> FindWrittenFormAsync(TagName tag, CancellationToken cancellationToken = default);
}

/// <summary>
/// An item a tag operation has to change.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="IsShown">Whether lists and filters show the item with the tag.</param>
public sealed record TagOperationItem(Id<MediaItem> ItemId, bool IsShown);
