using System.Globalization;
using Avalonia;
using Avalonia.Media;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Popup;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.Suggestions;

namespace MediaFileClassifier.Ui.Search.Suggestions;

/// <summary>
/// The "Values for tag:" section of the search popup (E09-S07-T03, D775): while the caret is in the value of an
/// operator (<c>tag:</c>, <c>collection:</c>, <c>type:</c>, <c>format:</c>, <c>folder:</c>, <c>favorite:</c>) it lists
/// up to <see cref="Limit"/> values that start with what is typed, and choosing one completes the text, because the
/// operator in the text is the source of the filter. It is shown in place of "Filter by".
/// </summary>
public sealed class OperatorValuesSection : ISearchPopupSection
{
    /// <summary>
    /// The most values offered.
    /// </summary>
    public const int Limit = 8;

    private readonly SuggestionDataCache cache;
    private readonly Localizer localizer;
    private QueryField shown;

    /// <summary>
    /// Initializes a new instance of the <see cref="OperatorValuesSection"/> class.
    /// </summary>
    /// <param name="cache">The suggestion data.</param>
    /// <param name="localizer">UI strings.</param>
    public OperatorValuesSection(SuggestionDataCache cache, Localizer localizer)
    {
        this.cache = cache;
        this.localizer = localizer;
    }

    /// <inheritdoc />
    public int Order => SearchPopupOrder.Tags;

    /// <inheritdoc />
    public string Header => localizer.Format("SearchPopup_Header_Values", QueryFields.NameOf(shown));

    /// <inheritdoc />
    public SearchPopupMode Modes => SearchPopupMode.Typing;

    /// <inheritdoc />
    public IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (OperatorValue.Find(context.Text, context.Caret) is not { } operatorValue)
        {
            return [];
        }

        // Collections or folders with the same name show as one row: the operator takes the name, and the filter it
        // makes covers every collection (folder) of that name, as typing it by hand does.
        var candidates = Candidates(operatorValue.Field);
        var used = UsedValues(context.Text, operatorValue);
        var values = SuggestionMatcher.Values(candidates.Select(candidate => candidate.Value), operatorValue.Prefix, used, Limit);
        shown = operatorValue.Field;
        return [.. values.Select(value => ToRow(candidates.First(candidate => string.Equals(candidate.Value, value, StringComparison.CurrentCultureIgnoreCase)), operatorValue))];
    }

    /// <inheritdoc />
    public SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        if (row.Payload is Completion completion && context.ReplaceText is { } replace)
        {
            // The value and a space; one that is already there is taken over instead of doubled.
            var end = completion.End;
            if (end < context.Text.Length && char.IsWhiteSpace(context.Text[end]))
            {
                end++;
            }

            replace(completion.Start, end - completion.Start, completion.Insert + " ");
        }

        return SearchPopupAfter.Close;
    }

    private static Geometry? Icon(string key) =>
        Application.Current?.TryGetResource(key, null, out var resource) == true ? resource as Geometry : null;

    private static string Count(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    private static string Quoted(string value) => value.Any(char.IsWhiteSpace) ? "\"" + value.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"" : value;

    // What the same operator already has elsewhere in the text isn't offered again.
    private static IEnumerable<string> UsedValues(string text, OperatorValue current) =>
        QueryParser.Parse(text).Nodes.OfType<FieldNode>()
            .Where(node => node.Field == current.Field && !(node.Span.Start <= current.ValueStart && current.ValueStart <= node.Span.End))
            .Select(node => node.Value);

    private List<Candidate> Candidates(QueryField field) => field switch
    {
        QueryField.Tag => [.. cache.Data.Tags.Select(tag => new Candidate(tag.Name, tag.Name, null, Count(tag.ItemCount), "Icon.Tag"))],
        QueryField.Collection =>
        [
            .. cache.Data.Collections.Select(collection => new Candidate(
                collection.Name, string.Join(" › ", collection.Path), null, collection.ItemCount is { } count ? Count(count) : null, "Icon.Collection")),
        ],
        QueryField.Folder => [.. cache.Data.Folders.Select(folder => new Candidate(folder.Name, folder.Name, folder.Path, null, "Icon.FolderOpen"))],
        QueryField.Format => [.. cache.Data.Formats.Select(format => new Candidate(format, format, null, null, null))],
        QueryField.Type => [new Candidate("image", "image", null, null, "Icon.Image"), new Candidate("video", "video", null, null, "Icon.Image")],
        QueryField.Favorite => [new Candidate("yes", "yes", null, null, "Icon.Favorite"), new Candidate("no", "no", null, null, null)],
        _ => [],
    };

    private SearchPopupRow ToRow(Candidate candidate, OperatorValue operatorValue) => new()
    {
        Text = candidate.Text,
        Caption = candidate.Caption,
        Trailing = candidate.Trailing,
        Icon = candidate.Icon is { } key ? Icon(key) : null,
        AutomationName = candidate.Trailing is { } count
            ? localizer.Format(count == "1" ? "SearchPopup_Row_ValueOne" : "SearchPopup_Row_Value", candidate.Text, count)
            : candidate.Text,
        Payload = new Completion(operatorValue.ValueStart, operatorValue.ValueEnd, Quoted(candidate.Value)),
    };

    private sealed record Candidate(string Value, string Text, string? Caption, string? Trailing, string? Icon);

    private sealed record Completion(int Start, int End, string Insert);
}
