using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediatR;

namespace MediaFileClassifier.UseCases.Search.Suggestions.LoadSuggestionData;

/// <summary>
/// Loads what the search suggestions match against for the open library (E09-S07-T01): every effective tag with its
/// item count, the collections with their paths, the indexed folders and the searchable formats. It reads the whole
/// tag list (about 1.3 s for 3,000 tags on 10,000 items), so it runs in the background, not per keystroke.
/// </summary>
/// <returns>The data; <see cref="SuggestionData.Empty"/> when no library is open.</returns>
public sealed record LoadSuggestionDataQuery : IRequest<SuggestionData>;

/// <summary>
/// Handles <see cref="LoadSuggestionDataQuery"/>. Collections, folders and formats come from the filters' own options,
/// so a suggestion means what the same choice in the filter panel means.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="filters">The filters, for their options.</param>
public sealed class LoadSuggestionDataQueryHandler(ILibrarySession session, FilterRegistry filters) : IRequestHandler<LoadSuggestionDataQuery, SuggestionData>
{
    /// <inheritdoc />
    public async Task<SuggestionData> Handle(LoadSuggestionDataQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return SuggestionData.Empty;
        }

        var tags = await library.Metadata.GetEffectiveTagsAsync(null, int.MaxValue, cancellationToken).ConfigureAwait(false);
        var collections = await OptionsAsync(QueryFilterIds.Collection, cancellationToken).ConfigureAwait(false);
        var folders = await OptionsAsync(QueryFilterIds.Folder, cancellationToken).ConfigureAwait(false);
        var formats = await OptionsAsync(QueryFilterIds.FileFormat, cancellationToken).ConfigureAwait(false);
        return new SuggestionData(
            [.. tags.Select(tag => new TagSource(tag.Tag.Value, tag.ItemCount))],
            Paths(collections),
            [.. folders.Select(folder => new FolderSource(folder.Value, LastSegment(folder.DisplayName ?? folder.Value), folder.DisplayName ?? folder.Value))],
            [.. formats.Select(format => format.Value).Order(StringComparer.OrdinalIgnoreCase)]);
    }

    // The collection options come as a tree, each parent before its children with its depth; a stack of names gives
    // each one's path.
    private static List<CollectionSource> Paths(IReadOnlyList<FilterOption> options)
    {
        var result = new List<CollectionSource>(options.Count);
        var parents = new List<string>();
        foreach (var option in options)
        {
            var name = option.DisplayName ?? option.Value;
            var depth = Math.Min(option.Depth, parents.Count);
            parents.RemoveRange(depth, parents.Count - depth);
            parents.Add(name);
            result.Add(new CollectionSource(option.Value, name, [.. parents], option.Count));
        }

        return result;
    }

    private static string LastSegment(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash < 0 ? trimmed : trimmed[(slash + 1)..];
    }

    private async ValueTask<IReadOnlyList<FilterOption>> OptionsAsync(string filterId, CancellationToken cancellationToken) =>
        filters.Find(filterId) is IFilterOptions options and IFilterDefinition { IsAvailable: true }
            ? await options.GetOptionsAsync(null, cancellationToken).ConfigureAwait(false)
            : [];
}
