using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;

namespace MediaFileClassifier.UseCases.Search.Query;

/// <summary>
/// Turns a parsed query into the filter model (E09-S10-T02): operators become the values the filter panel would set
/// for the same choice, and phrases, excluded words and field-restricted words become <see cref="TextMatch"/>es. It
/// also goes the other way, from filters to operators, for the search bar to show the panel's choices.
/// </summary>
/// <param name="filters">The registered filters; an operator whose filter isn't registered or available is plain text.</param>
/// <param name="formats">The file formats, for <c>format:</c> by ID or extension.</param>
public sealed class QueryMapper(FilterRegistry filters, IMediaFormatRegistry formats)
{
    // text: is what the item is about: everything but the text in the picture and the file name.
    private const SearchFields DescriptiveText = SearchFields.Title | SearchFields.Description | SearchFields.Tags | SearchFields.Transcript | SearchFields.Other;

    /// <summary>
    /// Maps a parsed query.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The filters, text and text conditions.</returns>
    public async ValueTask<QueryMapping> MapAsync(ParsedQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Nodes.Count == 0)
        {
            return QueryMapping.Empty with { Hints = query.Hints };
        }

        var mapping = new Builder(query, filters);
        foreach (var node in query.Nodes)
        {
            switch (node)
            {
                case TextNode text:
                    mapping.AddText(text);
                    break;
                case FieldNode { Field: QueryField.Ocr or QueryField.FileName or QueryField.Text } field:
                    mapping.AddFieldText(field, FieldsOf(field.Field));
                    break;
            }
        }

        var state = FilterState.Empty;
        state = MapTypes(query, mapping, state);
        state = MapFormats(query, mapping, state);
        state = MapFavorite(query, mapping, state);
        state = MapDates(query, mapping, state);
        state = MapTags(query, mapping, state);
        state = await MapFoldersAsync(query, mapping, state, cancellationToken).ConfigureAwait(false);
        state = await MapCollectionsAsync(query, mapping, state, cancellationToken).ConfigureAwait(false);
        return mapping.Build(state);
    }

    /// <summary>
    /// Writes filters as operators: the ones the query syntax can say exactly.
    /// </summary>
    /// <param name="state">The filters.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The operators, and the filters that have none.</returns>
    public async ValueTask<QueryOperators> ToOperatorsAsync(FilterState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var nodes = new List<FieldNode>();
        var unexpressed = new List<string>();
        foreach (var (id, value) in state.Values)
        {
            var written = (id, value) switch
            {
                (QueryFilterIds.MediaType, MultiSelectValue types) => WriteTypes(types, nodes),
                (QueryFilterIds.FileFormat, MultiSelectValue ids) => Write(ids.Values, QueryField.Format, nodes),
                (QueryFilterIds.Favorite, BooleanValue favorite) => Write([QueryValues.FormatYesNo(favorite.Value)], QueryField.Favorite, nodes),
                (QueryFilterIds.Date, DateRangeValue range) => WriteDates(range, nodes),
                (QueryFilterIds.Tags, IncludeExcludeValue tags) => WriteTags(tags, nodes),
                (QueryFilterIds.Folder, FolderValue folders) => await WriteFoldersAsync(folders, nodes, cancellationToken).ConfigureAwait(false),
                (QueryFilterIds.Collection, MultiSelectValue collections) => await WriteCollectionsAsync(collections, nodes, cancellationToken).ConfigureAwait(false),
                _ => false,
            };
            if (!written)
            {
                unexpressed.Add(id);
            }
        }

        return new QueryOperators(nodes, unexpressed);
    }

    private static SearchFields FieldsOf(QueryField field) => field switch
    {
        QueryField.Ocr => SearchFields.OcrText,
        QueryField.FileName => SearchFields.FileName,
        _ => DescriptiveText,
    };

    private static IEnumerable<FieldNode> Of(ParsedQuery query, QueryField field) => query.Nodes.OfType<FieldNode>().Where(node => node.Field == field);

    // Positive values, minus negative ones; only negative ones mean every other value. Nothing left is a contradiction.
    private static IReadOnlyList<string>? Select(IReadOnlyList<(FieldNode Node, string Value)> values, IEnumerable<string> all, Builder mapping)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var positive = values.Where(pair => !pair.Node.Negated).Select(pair => pair.Value).ToList();
        var negative = values.Where(pair => pair.Node.Negated).Select(pair => pair.Value).ToHashSet(StringComparer.Ordinal);
        var kept = (positive.Count > 0 ? positive : all).Where(value => !negative.Contains(value)).Distinct(StringComparer.Ordinal).ToList();
        if (kept.Count == 0)
        {
            mapping.Hint(values.Select(pair => pair.Node), QueryHintKind.Contradiction);
            return null;
        }

        return kept;
    }

    private static FilterValue? Last(IEnumerable<FilterValue?> values) => values.LastOrDefault();

    private static DateTimeOffset LocalMidnight(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue));

    private static bool WriteTypes(MultiSelectValue types, List<FieldNode> nodes)
    {
        var parsed = types.Values.Select(value => Enum.TryParse<MediaType>(value, out var type) && Enum.IsDefined(type) ? QueryValues.FormatType(type) : null).ToList();
        return !parsed.Contains(null) && Write(parsed!, QueryField.Type, nodes);
    }

    private static bool WriteDates(DateRangeValue range, List<FieldNode> nodes)
    {
        if (!string.IsNullOrWhiteSpace(range.Preset) || !IsMidnight(range.From) || !IsMidnight(range.To))
        {
            return false;
        }

        // after: is strict, so the day before the first day; before: the day after the last.
        if (range.From is { } from)
        {
            nodes.Add(Node(QueryField.After, QueryValues.FormatDay(DateOnly.FromDateTime(from.DateTime).AddDays(-1))));
        }

        if (range.To is { } to)
        {
            nodes.Add(Node(QueryField.Before, QueryValues.FormatDay(DateOnly.FromDateTime(to.DateTime))));
        }

        return true;

        static bool IsMidnight(DateTimeOffset? value) => value is not { } time || (time.TimeOfDay == TimeSpan.Zero && time.Year > 1);
    }

    // Only "all of these tags" can be written: repeated tag: operators all must hold.
    private static bool WriteTags(IncludeExcludeValue tags, List<FieldNode> nodes)
    {
        if (tags.Include.Count > 1 && !tags.MatchAll)
        {
            return false;
        }

        Write(tags.Include, QueryField.Tag, nodes);
        nodes.AddRange(tags.Exclude.Select(tag => Node(QueryField.Tag, tag) with { Negated = true }));
        return true;
    }

    private static bool Write(IEnumerable<string> values, QueryField field, List<FieldNode> nodes)
    {
        nodes.AddRange(values.Select(value => Node(field, value)));
        return true;
    }

    private static FieldNode Node(QueryField field, string value) => new(default, field, value, value.Any(char.IsWhiteSpace), Negated: false);

    private static string Normalise(string path) => string.Join('/', path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries));

    private static string LastSegment(string path) => path[(path.LastIndexOf('/') + 1)..];

    private FilterState MapTypes(ParsedQuery query, Builder mapping, FilterState state)
    {
        var values = Of(query, QueryField.Type).Select(node => (node, QueryValues.TryParseType(node.Value, out var type) ? type.ToString() : string.Empty)).ToList();
        if (values.Count == 0 || !mapping.Usable(QueryFilterIds.MediaType, values.Select(pair => pair.node)))
        {
            return state;
        }

        var selected = Select(values, Enum.GetNames<MediaType>(), mapping);
        return selected is null ? state : state.Set(QueryFilterIds.MediaType, new MultiSelectValue(selected));
    }

    private FilterState MapFormats(ParsedQuery query, Builder mapping, FilterState state)
    {
        var nodes = Of(query, QueryField.Format).ToList();
        if (nodes.Count == 0 || !mapping.Usable(QueryFilterIds.FileFormat, nodes))
        {
            return state;
        }

        var values = new List<(FieldNode, string)>();
        foreach (var node in nodes)
        {
            var extension = node.Value.Trim().TrimStart('.');
            var handler = formats.FindByFormatId(extension)
                ?? formats.Handlers.FirstOrDefault(handler => handler.Extensions.Any(item => item.Trim().TrimStart('.').Equals(extension, StringComparison.OrdinalIgnoreCase)));
            if (handler is null)
            {
                mapping.Fallback(node, QueryHintKind.InvalidValue);
                continue;
            }

            values.Add((node, handler.FormatId));
        }

        var selected = Select(values, formats.Handlers.Select(handler => handler.FormatId), mapping);
        return selected is null ? state : state.Set(QueryFilterIds.FileFormat, new MultiSelectValue(selected));
    }

    private FilterState MapFavorite(ParsedQuery query, Builder mapping, FilterState state)
    {
        var nodes = Of(query, QueryField.Favorite).ToList();
        if (nodes.Count == 0 || !mapping.Usable(QueryFilterIds.Favorite, nodes))
        {
            return state;
        }

        // The last one wins; a minus turns the answer round.
        var value = Last(nodes.Select(node => QueryValues.TryParseYesNo(node.Value, out var yes) ? new BooleanValue(yes != node.Negated) : null));
        return state.Set(QueryFilterIds.Favorite, value);
    }

    private FilterState MapDates(ParsedQuery query, Builder mapping, FilterState state)
    {
        var nodes = Of(query, QueryField.After).Concat(Of(query, QueryField.Before)).ToList();
        if (nodes.Count == 0 || !mapping.Usable(QueryFilterIds.Date, nodes))
        {
            return state;
        }

        // after: starts after the whole period and before: ends where it starts; with a minus, the other way round.
        // Several of them all hold: the latest start and the earliest end.
        DateOnly? from = null;
        DateOnly? to = null;
        foreach (var node in nodes)
        {
            if (!QueryValues.TryParsePeriod(node.Value, out var start, out var end))
            {
                continue;
            }

            if ((node.Field == QueryField.After) != node.Negated)
            {
                var first = node.Negated ? start : end;
                from = from is { } earlier && earlier > first ? earlier : first;
            }
            else
            {
                var last = node.Negated ? end : start;
                to = to is { } later && later < last ? later : last;
            }
        }

        // The range starts on From and ends before To: nothing fits when it starts at or after its end.
        if (from is { } begin && to is { } finish && begin >= finish)
        {
            mapping.Hint(nodes, QueryHintKind.Contradiction);
            return state;
        }

        return state.Set(QueryFilterIds.Date, new DateRangeValue(null, from is { } f ? LocalMidnight(f) : null, to is { } t ? LocalMidnight(t) : null));
    }

    private FilterState MapTags(ParsedQuery query, Builder mapping, FilterState state)
    {
        var nodes = Of(query, QueryField.Tag).ToList();
        if (nodes.Count == 0 || !mapping.Usable(QueryFilterIds.Tags, nodes))
        {
            return state;
        }

        var include = nodes.Where(node => !node.Negated).Select(node => node.Value).ToList();
        var exclude = nodes.Where(node => node.Negated).Select(node => node.Value).ToList();
        return state.Set(QueryFilterIds.Tags, new IncludeExcludeValue(include, exclude, matchAll: true));
    }

    private async ValueTask<FilterState> MapFoldersAsync(ParsedQuery query, Builder mapping, FilterState state, CancellationToken cancellationToken)
    {
        var nodes = Of(query, QueryField.Folder).ToList();
        if (nodes.Count == 0 || !mapping.Usable(QueryFilterIds.Folder, nodes) || filters.Find(QueryFilterIds.Folder) is not IFilterOptions options)
        {
            return state;
        }

        // The indexed folders, by their path with '/' separators.
        var roots = (await options.GetOptionsAsync(null, cancellationToken).ConfigureAwait(false))
            .Select(option => (option.Value, Path: Normalise(option.DisplayName ?? option.Value)))
            .ToList();
        var values = new List<string>();
        foreach (var node in nodes)
        {
            var path = Normalise(node.Value);
            var found = roots.SelectMany(root => Inside(root.Path, path) is { } subfolder ? [subfolder.Length == 0 ? root.Value : $"{root.Value}/{subfolder}"] : Array.Empty<string>()).ToList();
            if (found.Count == 0)
            {
                mapping.Fallback(node, QueryHintKind.NotFound);
            }

            values.AddRange(found);
        }

        return values.Count == 0 ? state : state.Set(QueryFilterIds.Folder, new FolderValue(values, includeSubfolders: true));

        // The subfolder a typed path names inside an indexed folder: given by the folder's full path or by its name.
        static string? Inside(string root, string path)
        {
            foreach (var prefix in new[] { root, LastSegment(root) }.Where(prefix => prefix.Length > 0))
            {
                if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Empty;
                }

                if (path.Length > prefix.Length && path[prefix.Length] == '/' && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return path[(prefix.Length + 1)..];
                }
            }

            return null;
        }
    }

    private async ValueTask<FilterState> MapCollectionsAsync(ParsedQuery query, Builder mapping, FilterState state, CancellationToken cancellationToken)
    {
        var nodes = Of(query, QueryField.Collection).ToList();
        if (nodes.Count == 0 || !mapping.Usable(QueryFilterIds.Collection, nodes) || filters.Find(QueryFilterIds.Collection) is not IFilterOptions options)
        {
            return state;
        }

        var collections = await options.GetOptionsAsync(null, cancellationToken).ConfigureAwait(false);
        var values = new List<string>();
        foreach (var node in nodes)
        {
            // With its sub-collections, like a folder with its subfolders.
            var found = collections.Where(option => string.Equals(option.DisplayName, node.Value, StringComparison.OrdinalIgnoreCase)).Select(option => SubOptionValue.With(option.Value)).ToList();
            if (found.Count == 0)
            {
                mapping.Fallback(node, QueryHintKind.NotFound);
            }

            values.AddRange(found);
        }

        return values.Count == 0 ? state : state.Set(QueryFilterIds.Collection, new MultiSelectValue(values));
    }

    private async ValueTask<bool> WriteFoldersAsync(FolderValue folders, List<FieldNode> nodes, CancellationToken cancellationToken)
    {
        if (!folders.IncludeSubfolders || filters.Find(QueryFilterIds.Folder) is not IFilterOptions options)
        {
            return false;
        }

        var roots = (await options.GetOptionsAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(option => option.Value, StringComparer.OrdinalIgnoreCase);
        var paths = new List<string>();
        foreach (var folder in folders.Folders)
        {
            var slash = folder.IndexOf('/', StringComparison.Ordinal);
            var (id, subfolder) = slash < 0 ? (folder, string.Empty) : (folder[..slash], folder[(slash + 1)..]);
            if (!roots.TryGetValue(id, out var root))
            {
                return false;
            }

            var path = Normalise(root.DisplayName ?? root.Value);
            paths.Add(subfolder.Length == 0 ? path : $"{path}/{subfolder}");
        }

        return Write(paths, QueryField.Folder, nodes);
    }

    private async ValueTask<bool> WriteCollectionsAsync(MultiSelectValue collections, List<FieldNode> nodes, CancellationToken cancellationToken)
    {
        if (!collections.Values.All(SubOptionValue.Includes) || filters.Find(QueryFilterIds.Collection) is not IFilterOptions options)
        {
            return false;
        }

        var all = await options.GetOptionsAsync(null, cancellationToken).ConfigureAwait(false);
        var names = new List<string>();
        foreach (var value in collections.Values)
        {
            var id = SubOptionValue.Of(value);
            var option = all.FirstOrDefault(option => option.Value.Equals(id, StringComparison.OrdinalIgnoreCase));

            // A name another collection shares would find both.
            if (option?.DisplayName is not { } name || all.Count(other => string.Equals(other.DisplayName, name, StringComparison.OrdinalIgnoreCase)) > 1)
            {
                return false;
            }

            names.Add(name);
        }

        return Write(names, QueryField.Collection, nodes);
    }

    // Collects the text and hints while the query is mapped.
    private sealed class Builder(ParsedQuery query, FilterRegistry registry)
    {
        private readonly List<string> words = [];
        private readonly List<TextMatch> matches = [];
        private readonly List<QueryHint> hints = [.. query.Hints];
        private readonly HashSet<QueryNode> fallbacks = [];

        public void AddText(TextNode node)
        {
            if (node.Negated)
            {
                matches.Add(new TextMatch(node.Text, Exclude: true));
                return;
            }

            words.Add(node.Text);
            if (node.IsPhrase)
            {
                matches.Add(new TextMatch(node.Text));
            }
        }

        public void AddFieldText(FieldNode node, SearchFields fields)
        {
            if (!node.Negated)
            {
                words.Add(node.Value);
            }

            // A single word may be the start of a longer one, like a plain word; a phrase is exact, and so is an
            // excluded word, so -cat doesn't drop "category".
            var prefix = !node.Negated && !node.IsPhrase && !node.Value.Any(char.IsWhiteSpace);
            matches.Add(new TextMatch(node.Value, fields, prefix, node.Negated));
        }

        // Whether the filter of these operators can be set now; if not, they are plain text with a hint.
        public bool Usable(string filterId, IEnumerable<FieldNode> nodes)
        {
            if (registry.Find(filterId) is { IsAvailable: true })
            {
                return true;
            }

            foreach (var node in nodes)
            {
                Fallback(node, QueryHintKind.Unavailable);
            }

            return false;
        }

        public void Hint(IEnumerable<QueryNode> nodes, QueryHintKind kind) => hints.AddRange(nodes.Select(node => new QueryHint(node.Span, kind)));

        // The operator as typed becomes plain text, like text the parser didn't understand.
        public void Fallback(QueryNode node, QueryHintKind kind)
        {
            if (fallbacks.Add(node))
            {
                words.Add(query.Text.Substring(node.Span.Start, node.Span.Length));
                hints.Add(new QueryHint(node.Span, kind));
            }
        }

        public QueryMapping Build(FilterState state) =>
            new(state, string.Join(' ', words), matches, [.. hints.OrderBy(hint => hint.Span.Start)]);
    }
}
