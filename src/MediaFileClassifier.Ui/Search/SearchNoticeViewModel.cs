using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Search;

/// <summary>
/// The notice bar above the results while a search is on (E09-S01-T05): how many results, a hint when the semantic
/// search could not run, and the "Show N less relevant results" option.
/// </summary>
public sealed partial class SearchNoticeViewModel : ViewModelBase
{
    private readonly SearchResultSource source;
    private readonly Localizer localizer;
    private readonly SearchQuerySync? sync;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchNoticeViewModel"/> class.
    /// </summary>
    /// <param name="source">The search results.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="sync">Says which part of the search text was searched as plain text (E09-S10-T03), or
    /// <see langword="null"/> for no hint about it.</param>
    public SearchNoticeViewModel(SearchResultSource source, Localizer localizer, SearchQuerySync? sync = null)
    {
        this.source = source;
        this.localizer = localizer;
        this.sync = sync;
        if (sync is not null)
        {
            sync.Changed += (_, _) => UpdateQueryHint();
            localizer.Changed += (_, _) => UpdateQueryHint();
            UpdateQueryHint();
        }

        source.SummaryChanged += (_, _) => Dispatcher.UIThread.Post(Update);
        Update();
    }

    /// <summary>
    /// Gets a value indicating whether the bar shows.
    /// </summary>
    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    /// <summary>
    /// Gets the result count line.
    /// </summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    /// <summary>
    /// Gets what the semantic search could not do, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Hint { get; private set; }

    /// <summary>
    /// Gets the quiet extra line about a part of the search text that was searched as plain text (D789), or
    /// <see langword="null"/> when the whole text was understood.
    /// </summary>
    [ObservableProperty]
    public partial string? QueryHint { get; private set; }

    /// <summary>
    /// Gets the text of the less relevant option, or <see langword="null"/> when there is none to show.
    /// </summary>
    [ObservableProperty]
    public partial string? LessRelevantText { get; private set; }

    /// <summary>
    /// Shows or hides the less relevant results.
    /// </summary>
    [RelayCommand]
    public void ToggleLessRelevant() => source.SetShowLessRelevant(!source.ShowLessRelevant);

    /// <summary>
    /// Opens the syntax help, from the hint's "Syntax help" link.
    /// </summary>
    [RelayCommand]
    public void ShowSyntaxHelp() => sync?.RequestHelp();

    private void UpdateQueryHint()
    {
        QueryHint = sync?.Hint is { } hint ? Describe(hint) : null;
    }

    private string Describe(SearchQueryHint hint)
    {
        var field = hint.Field is { } name && QueryFields.TryParse(name, out var known) ? known : (QueryField?)null;
        return hint.Kind switch
        {
            QueryHintKind.UnknownField => localizer.Format("SearchHint_UnknownOperator", hint.Token),
            QueryHintKind.InvalidValue => localizer.Format("SearchHint_UnknownValue", hint.Token, localizer.Get(field switch
            {
                QueryField.Type => "SearchHint_Noun_Type",
                QueryField.Format => "SearchHint_Noun_Format",
                QueryField.Favorite => "SearchHint_Noun_Favorite",
                _ => "SearchHint_Noun_Date",
            })),
            QueryHintKind.NotFound => localizer.Format("SearchHint_NoSuchEntity", field is { } named ? QueryFields.NameOf(named) : hint.Field ?? string.Empty, hint.Value),
            QueryHintKind.UnclosedQuote => localizer.Format("SearchHint_OpenQuote", hint.Token),
            QueryHintKind.EmptyValue => localizer.Format("SearchHint_EmptyValue", hint.Token),
            QueryHintKind.NegationNotSupported => localizer.Format("SearchHint_NoNegation", hint.Token),
            QueryHintKind.Unavailable => localizer.Format("SearchHint_Unavailable", hint.Token),
            _ => localizer.Get("SearchHint_Contradiction"),
        };
    }

    private void Update()
    {
        if (source.Summary is not { } summary)
        {
            IsVisible = false;
            return;
        }

        var similar = summary.SimilarTo is not null;
        Message = (summary.TotalCount, similar) switch
        {
            (0, false) => localizer.Get("Search_NoResults"),
            (1, false) => localizer.Get("Search_OneResult"),
            (_, false) => localizer.Format("Search_Results", summary.TotalCount),
            (0, true) => localizer.Get("Search_NoSimilarResults"),
            (1, true) => localizer.Get("Search_OneSimilarResult"),
            (_, true) => localizer.Format("Search_SimilarResults", summary.TotalCount),
        };
        Hint = summary.Mode == SearchMode.Image ? ImageHint(summary.Semantic) : summary.Semantic switch
        {
            SemanticSearchStatus.ModelMissing => localizer.Get("Search_Hint_ModelMissing"),
            SemanticSearchStatus.IndexNotReady => localizer.Get("Search_Hint_IndexNotReady"),
            SemanticSearchStatus.Failed => localizer.Get("Search_Hint_Failed"),
            SemanticSearchStatus.NotAnalyzed => localizer.Get(summary.SimilarTo is { IsSingle: false } ? "Search_Hint_NotAnalyzedSeveral" : "Search_Hint_NotAnalyzed"),
            SemanticSearchStatus.Outdated => localizer.Get("Search_Hint_Outdated"),
            _ => null,
        };
        if (Hint is null && summary.SkippedCount > 0)
        {
            // D051: the items analyzed with an older model are left out of the semantic search until re-indexed.
            Hint = localizer.Format("Search_Hint_SkippedOutdated", summary.SkippedCount);
        }

        if (Hint is null && summary.SimilarTo is { IsSingle: false } several && summary.UsedItemCount is > 0 && summary.UsedItemCount < several.ItemIds.Count)
        {
            // E09-S11: the items that aren't analyzed yet don't count towards the query.
            Hint = localizer.Format("Search_Hint_SomeItemsUsed", summary.UsedItemCount, several.ItemIds.Count);
        }

        LessRelevantText = summary.ShowLessRelevant
            ? localizer.Get("Search_HideLessRelevant")
            : summary.LessRelevantCount > 0 ? localizer.Format("Search_ShowLessRelevant", summary.LessRelevantCount) : null;
        IsVisible = true;
    }

    // An image search has no text results to fall back on (E09-S04).
    private string? ImageHint(SemanticSearchStatus status) => status switch
    {
        SemanticSearchStatus.ModelMissing => localizer.Get("Search_Hint_Image_ModelMissing"),
        SemanticSearchStatus.IndexNotReady => localizer.Get("Search_Hint_Image_IndexNotReady"),
        SemanticSearchStatus.Failed => localizer.Get("Search_Hint_Image_Failed"),
        _ => null,
    };
}
