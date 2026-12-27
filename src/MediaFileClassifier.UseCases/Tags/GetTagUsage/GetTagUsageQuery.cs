using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.GetTagUsage;

/// <summary>
/// Gets what the rename, merge and delete dialogs say about tags: the items that show at least one of them, and the saved
/// searches that filter by one (D1179).
/// </summary>
/// <param name="Tags">The tags.</param>
public sealed record GetTagUsageQuery(IReadOnlyList<TagName> Tags) : IRequest<TagUsageDetails>;

/// <summary>
/// Where tags are used.
/// </summary>
/// <param name="Counts">The items.</param>
/// <param name="SavedSearches">The names of the saved searches, in the order of their names.</param>
public sealed record TagUsageDetails(TagCounts Counts, IReadOnlyList<string> SavedSearches);

/// <summary>
/// Handles <see cref="GetTagUsageQuery"/>. A saved search uses a tag through the Tags filter or a <c>tag:</c> operator in its
/// text, by the tag's name or its other-language form, since the filter finds either.
/// </summary>
/// <param name="session">The open library.</param>
/// <param name="serializer">Reads the stored filters.</param>
/// <param name="operators">Reads the operators in a search text.</param>
public sealed class GetTagUsageQueryHandler(ILibrarySession session, FilterStateSerializer serializer, QueryMapper operators) : IRequestHandler<GetTagUsageQuery, TagUsageDetails>
{
    /// <inheritdoc />
    public async Task<TagUsageDetails> Handle(GetTagUsageQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library || request.Tags.Count == 0)
        {
            return new TagUsageDetails(TagCounts.None, []);
        }

        var names = request.Tags.Select(tag => tag.Value)
            .Concat(request.Tags.Select(tag => TagDictionary.Default.Translate(tag.Value)).OfType<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var searches = new List<string>();
        foreach (var search in await library.SavedSearches.GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await UsesAsync(search, names, cancellationToken).ConfigureAwait(false))
            {
                searches.Add(search.Name);
            }
        }

        var counts = await library.Tags.CountItemsAsync(request.Tags, cancellationToken).ConfigureAwait(false);
        return new TagUsageDetails(counts, [.. searches.Order(StringComparer.CurrentCultureIgnoreCase)]);
    }

    private static bool Uses(FilterState filters, HashSet<string> names) =>
        filters.Get(QueryFilterIds.Tags) is IncludeExcludeValue tags && tags.Include.Concat(tags.Exclude).Any(names.Contains);

    private async Task<bool> UsesAsync(SavedSearch search, HashSet<string> names, CancellationToken cancellationToken) =>
        Uses(serializer.Deserialize(search.Query.FiltersJson), names)
        || (search.Query.Text.Length > 0
            && Uses((await operators.MapAsync(QueryParser.Parse(search.Query.Text), cancellationToken).ConfigureAwait(false)).Filters, names));
}
