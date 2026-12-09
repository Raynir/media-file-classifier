using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;

/// <summary>
/// Lists the saved searches of the open library, A–Z ignoring case in the UI culture (E09-S09, D781).
/// </summary>
public sealed record GetSavedSearchesQuery : IRequest<IReadOnlyList<SavedSearchSummary>>;

/// <summary>
/// A saved search as the navigation panel lists it.
/// </summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">The kind of search it runs.</param>
/// <param name="Detail">The picture's file name of an image search, or the first item's name of a "find similar" search.</param>
public sealed record SavedSearchSummary(Id<SavedSearch> Id, string Name, SavedSearchKind Kind, string? Detail = null);

/// <summary>
/// Handles <see cref="GetSavedSearchesQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
public sealed class GetSavedSearchesQueryHandler(ILibrarySession session) : IRequestHandler<GetSavedSearchesQuery, IReadOnlyList<SavedSearchSummary>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<SavedSearchSummary>> Handle(GetSavedSearchesQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return [];
        }

        var all = await library.SavedSearches.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
        return
        [
            .. all.Select(Summarize).OrderBy(summary => summary.Name, comparer).ThenBy(summary => summary.Id.Value),
        ];
    }

    private static SavedSearchSummary Summarize(SavedSearch saved)
    {
        var query = saved.Query;
        var detail = query.Kind switch
        {
            SavedSearchKind.Image => query.ImageName,
            SavedSearchKind.Similar => query.SimilarName,
            _ => null,
        };
        return new SavedSearchSummary(saved.Id, saved.Name, query.Kind, detail);
    }
}
