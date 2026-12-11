using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.LoadReferenceImage;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.History.RecordSearch;

/// <summary>
/// Records a search the user ran in the open library's history (E09-S08-T01, D777). <see cref="SearchHistoryRecorder"/>
/// sends it once the user paused on the results or opened one of them.
/// </summary>
/// <param name="Search">What was searched for.</param>
public sealed record RecordSearchCommand(ExecutedSearch Search) : IRequest<bool>;

/// <summary>
/// A search to record: exactly one of the text, the similar items or the picture, and the filters.
/// </summary>
/// <param name="Mode">What was searched for.</param>
/// <param name="Text">The search text; empty for the other modes.</param>
/// <param name="Filters">The filters in force.</param>
/// <param name="Similar">The items of a similar search.</param>
/// <param name="Image">The picture of an image search.</param>
/// <param name="MatchKey">What makes two searches the same (<see cref="SearchHistoryKeys"/>).</param>
public sealed record ExecutedSearch(
    SearchHistoryMode Mode,
    string Text,
    FilterState Filters,
    SimilarSource? Similar,
    ReferenceImage? Image,
    string MatchKey);
