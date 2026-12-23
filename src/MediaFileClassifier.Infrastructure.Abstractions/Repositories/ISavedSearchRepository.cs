using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Searches;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The saved searches of an open library (E09-S09). Names are unique ignoring case and surrounding spaces; the check runs
/// inside the writer transaction, so two searches with the same name can't both be saved.
/// </summary>
public interface ISavedSearchRepository
{
    /// <summary>
    /// Raised after a write through this repository changed saved searches has committed, on the writing thread.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets every saved search.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The saved searches, in no particular order.</returns>
    Task<IReadOnlyList<SavedSearch>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets what the navigation panel lists of every saved search, without the picture and embedding of image searches.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The listings, in no particular order.</returns>
    Task<IReadOnlyList<SavedSearchListing>> GetListingsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a saved search.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The saved search, or <see langword="null"/> if there's none with the ID.</returns>
    Task<SavedSearch?> GetAsync(Id<SavedSearch> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a saved search, unless another one has the same name.
    /// </summary>
    /// <param name="search">The saved search.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it was added; <see langword="false"/> when the name is taken.</returns>
    Task<bool> AddAsync(SavedSearch search, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames a saved search, unless another one has the new name. Changing only the case of its own name is allowed.
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="name">The new name; it must pass <see cref="SavedSearch.IsValidName"/>.</param>
    /// <param name="now">The time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened.</returns>
    Task<SavedSearchWriteOutcome> RenameAsync(Id<SavedSearch> id, string name, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the search a saved search runs (D784).
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="query">The search.</param>
    /// <param name="now">The time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it existed.</returns>
    Task<bool> UpdateAsync(Id<SavedSearch> id, SavedSearchQuery query, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a saved search. Nothing else is touched (D785).
    /// </summary>
    /// <param name="id">Its ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Whether it existed.</returns>
    Task<bool> DeleteAsync(Id<SavedSearch> id, CancellationToken cancellationToken = default);
}

/// <summary>
/// What renaming a saved search did.
/// </summary>
public enum SavedSearchWriteOutcome
{
    /// <summary>It was renamed.</summary>
    Done,

    /// <summary>There is no saved search with the ID.</summary>
    NotFound,

    /// <summary>Another saved search has the name.</summary>
    NameTaken,
}

/// <summary>
/// The columns of a saved search that a list needs; the BLOB columns of an image search stay in the database.
/// </summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">The kind of search it runs, as stored.</param>
/// <param name="SimilarItemIds">The items of a "find similar" search.</param>
/// <param name="SimilarName">The first item's file name of a "find similar" search.</param>
/// <param name="ImageName">The reference picture's file name of an image search.</param>
/// <param name="HasImage">Whether an image search still has its embedding, model and a non-empty picture, which the list doesn't load.</param>
public sealed record SavedSearchListing(
    Id<SavedSearch> Id,
    string Name,
    SavedSearchKind Kind,
    IReadOnlyList<Id<MediaItem>> SimilarItemIds,
    string? SimilarName,
    string? ImageName,
    bool HasImage);
