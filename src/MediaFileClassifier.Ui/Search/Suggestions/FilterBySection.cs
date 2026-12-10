using System.Globalization;
using Avalonia;
using Avalonia.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediaFileClassifier.UseCases.Search.Suggestions;

namespace MediaFileClassifier.Ui.Search.Suggestions;

/// <summary>
/// The "Filter by" section of the search popup (E09-S07-T02, D773, DNEW-3): tags first (up to
/// <see cref="SuggestionMatcher.TagLimit"/>), then collections (up to <see cref="SuggestionMatcher.CollectionLimit"/>),
/// that start with the word under the caret. The rows come from the in-memory <see cref="SuggestionDataCache"/>, so
/// every keystroke is answered at once. A value already in the filter isn't offered; the kind is captioned only when
/// both kinds are listed.
/// </summary>
public sealed class FilterBySection : ISearchPopupSection
{
    private readonly SuggestionDataCache cache;
    private readonly SearchResultSource source;
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterBySection"/> class.
    /// </summary>
    /// <param name="cache">The suggestion data.</param>
    /// <param name="source">The search whose filters a chosen row changes and whose values aren't offered again.</param>
    /// <param name="localizer">UI strings.</param>
    public FilterBySection(SuggestionDataCache cache, SearchResultSource source, Localizer localizer)
    {
        this.cache = cache;
        this.source = source;
        this.localizer = localizer;
    }

    /// <inheritdoc />
    public int Order => SearchPopupOrder.Tags;

    /// <inheritdoc />
    public string Header => localizer.Get("SearchPopup_Header_Filter");

    /// <inheritdoc />
    public SearchPopupMode Modes => SearchPopupMode.Typing;

    /// <inheritdoc />
    public IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (CaretWord.Find(context.Text, context.Caret) is not { } word)
        {
            return [];
        }

        var data = cache.Data;
        var tags = SuggestionMatcher.Tags(data, word.Prefix, UsedTags());
        var collections = SuggestionMatcher.Collections(data, word.Prefix, UsedCollections());
        var mixed = tags.Count > 0 && collections.Count > 0;
        var rows = new List<SearchPopupRow>(tags.Count + collections.Count);
        rows.AddRange(tags.Select(tag => TagRow(tag, mixed)));
        rows.AddRange(collections.Select(collection => CollectionRow(collection, mixed)));
        return rows;
    }

    /// <inheritdoc />
    public SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        return SearchPopupAfter.Close;
    }

    private static Geometry? Icon(string key) =>
        Application.Current?.TryGetResource(key, null, out var resource) == true ? resource as Geometry : null;

    private static string Count(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    private IEnumerable<string> UsedTags() =>
        source.Filters.Get(QueryFilterIds.Tags) is IncludeExcludeValue tags ? [.. tags.Include, .. tags.Exclude] : [];

    private IEnumerable<string> UsedCollections() =>
        source.Filters.Get(QueryFilterIds.Collection) is MultiSelectValue collections ? collections.Values.Select(SubOptionValue.Of) : [];

    private SearchPopupRow TagRow(TagSource tag, bool mixed) => new()
    {
        Text = tag.Name,
        Caption = mixed ? localizer.Get("SearchPopup_Kind_Tag") : null,
        Trailing = Count(tag.ItemCount),
        Icon = Icon("Icon.Tag"),
        AutomationName = localizer.Format("SearchPopup_Row_Tag", tag.Name, Count(tag.ItemCount)),
        Payload = tag,
    };

    private SearchPopupRow CollectionRow(CollectionSource collection, bool mixed)
    {
        var text = string.Join(" › ", collection.Path);
        return new SearchPopupRow
        {
            Text = text,
            Caption = mixed ? localizer.Get("SearchPopup_Kind_Collection") : null,
            Trailing = collection.ItemCount is { } count ? Count(count) : null,
            Icon = Icon("Icon.Collection"),
            AutomationName = collection.ItemCount is { } items
                ? localizer.Format("SearchPopup_Row_Collection", text, Count(items))
                : localizer.Format("SearchPopup_Row_CollectionNoCount", text),
            Payload = collection,
        };
    }
}
