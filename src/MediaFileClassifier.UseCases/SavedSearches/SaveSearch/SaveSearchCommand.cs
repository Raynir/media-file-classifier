using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.SaveSearch;

/// <summary>
/// Saves a search under a name (E09-S09-T01, D783).
/// </summary>
/// <param name="Name">The name; trimmed, 1 to 100 characters, unique ignoring case.</param>
/// <param name="Search">The search.</param>
public sealed record SaveSearchCommand(string Name, SearchDefinition Search) : IRequest<SaveSearchResult>;

/// <summary>
/// What saving a search did.
/// </summary>
/// <param name="Outcome">The outcome.</param>
/// <param name="Id">The new saved search, when it was saved.</param>
public sealed record SaveSearchResult(SaveSearchOutcome Outcome, Id<SavedSearch>? Id = null);

/// <summary>
/// The outcome of saving or updating a search.
/// </summary>
public enum SaveSearchOutcome
{
    /// <summary>It was saved.</summary>
    Saved,

    /// <summary>The name is blank or longer than <see cref="SavedSearch.MaxNameLength"/> characters.</summary>
    InvalidName,

    /// <summary>Another saved search has the name.</summary>
    NameTaken,

    /// <summary>There's no text, picture, "find similar" item or filter to save.</summary>
    NothingToSave,

    /// <summary>The picture of an image search couldn't be encoded or copied, e.g. no image search model is installed.</summary>
    ImageUnavailable,

    /// <summary>No library is open, or the saved search to update is gone.</summary>
    NotFound,
}
