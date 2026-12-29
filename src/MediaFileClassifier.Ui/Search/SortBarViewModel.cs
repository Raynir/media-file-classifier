using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Search.SearchResults;

namespace MediaFileClassifier.Ui.Search;

/// <summary>
/// The sort control at the end of the results header (E10-S04-T02): a dropdown of sort modes and a button for the
/// direction. Relevance is offered only while searching, and has no direction. It reads and writes the order through
/// <see cref="SearchResultSource.SetSort"/>, which remembers it separately for searching and browsing, so it follows
/// the context as the search text comes and goes.
/// </summary>
public sealed partial class SortBarViewModel : ViewModelBase
{
    private readonly SearchResultSource source;
    private readonly Localizer localizer;
    private readonly SortOptionViewModel[] options;
    private bool isSyncing;

    /// <summary>
    /// Initializes a new instance of the <see cref="SortBarViewModel"/> class.
    /// </summary>
    /// <param name="source">The results to sort.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="persistence">Keeps the orders across restarts. The bar doesn't call it; taking it makes the
    /// container build it with the sort UI, so the remembered orders apply from the start.</param>
    public SortBarViewModel(SearchResultSource source, Localizer localizer, SortStatePersistence? persistence = null)
    {
        _ = persistence;
        this.source = source;
        this.localizer = localizer;
        options =
        [
            new(SortMode.Relevance, localizer.Get("Sort_Relevance")),
            new(SortMode.Name, localizer.Get("Sort_Name")),
            new(SortMode.Date, localizer.Get("Sort_Date")),
            new(SortMode.Size, localizer.Get("Sort_Size")),
            new(SortMode.ImportDate, localizer.Get("Sort_ImportDate")),
            new(SortMode.Manual, localizer.Get("Sort_Manual")),
        ];
        source.Changed += (_, _) => UiDispatch.Post(Sync);
        source.SortFieldsChanged += (_, _) => UiDispatch.Post(Sync);
        Sync();
    }

    /// <summary>
    /// Gets the modes offered now: every mode while searching, all but relevance while browsing, and then the custom
    /// fields that can be sorted by, under a divider (E07-S06).
    /// </summary>
    public ObservableCollection<SortOptionViewModel> Modes { get; } = [];

    /// <summary>
    /// Gets or sets the mode chosen. Picking another one sorts by it in its usual direction: names A to Z and
    /// choices in the order of their list, the others newest or largest first.
    /// </summary>
    [ObservableProperty]
    public partial SortOptionViewModel? SelectedMode { get; set; }

    /// <summary>
    /// Gets a value indicating whether the order runs descending.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDescending { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the direction button shows: not for relevance, which is always best first.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDirectionVisible { get; private set; }

    /// <summary>
    /// Gets the direction's name, for the button's accessible name and tooltip: "Ascending" or "Descending".
    /// </summary>
    [ObservableProperty]
    public partial string DirectionText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the dropdown's tooltip: "Sort", or the reason the manual order is paused while searching.
    /// </summary>
    [ObservableProperty]
    public partial string? SortTip { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the arrow on the direction button.
    /// </summary>
    [ObservableProperty]
    public partial string DirectionGlyph { get; private set; } = string.Empty;

    [RelayCommand]
    private void ToggleDirection()
    {
        var sort = source.Sort;
        if (sort.Mode is not (SortMode.Relevance or SortMode.Manual))
        {
            source.SetSort(sort with { Descending = !sort.Descending });
        }
    }

    /// <summary>
    /// Sorts by a mode, as a click on a list column header does: the mode in force flips its direction, any other one
    /// sorts in its usual direction.
    /// </summary>
    /// <param name="mode">The mode.</param>
    public void SortBy(SortMode mode)
    {
        var sort = source.Sort;
        source.SetSort(sort.Mode == mode && mode is not (SortMode.Relevance or SortMode.Manual) ? sort with { Descending = !sort.Descending } : SortChoice.Natural(mode));
    }

    partial void OnSelectedModeChanged(SortOptionViewModel? value)
    {
        if (!isSyncing && value is not null && !value.Matches(source.Sort))
        {
            source.SetSort(value.Field is { } field ? SortChoice.Natural(field) : value.Mode == SortMode.Manual ? SortChoice.ManualOrder : SortChoice.Natural(value.Mode));
        }
    }

    private void Sync()
    {
        isSyncing = true;
        try
        {
            // Relevance only while searching; the manual order only in a collection, and not while searching (D701).
            var offered = options.Where(option => option.Mode switch
            {
                SortMode.Relevance => source.IsSearchContext,
                SortMode.Manual => source.IsCollectionOpen && !source.IsSearchContext,
                _ => true,
            }).Concat(source.SortFields.Select((field, i) => new SortOptionViewModel(SortMode.CustomField, field.Name, field, HasDivider: i == 0))).ToList();
            if (!Modes.SequenceEqual(offered))
            {
                Modes.Clear();
                foreach (var option in offered)
                {
                    Modes.Add(option);
                }
            }

            var sort = source.Sort;
            SelectedMode = offered.FirstOrDefault(option => option.Matches(sort));
            IsDescending = sort.Descending;
            IsDirectionVisible = sort.Mode is not (SortMode.Relevance or SortMode.Manual);
            SortTip = localizer.Get(source.IsManualPaused ? "Sort_ManualPaused" : "Sort_Label");
            DirectionText = localizer.Get(sort.Descending ? "Sort_Descending" : "Sort_Ascending");
            DirectionGlyph = sort.Descending ? "↓" : "↑";
        }
        finally
        {
            isSyncing = false;
        }
    }
}
