using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.SearchResults;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Search.Filters;

/// <summary>
/// The filters above the results (E10-S02): the quick chips (All, Images, Videos, Favorites) and the "Filters" button
/// whose flyout holds a control for every available filter. It reads and writes
/// the filters through <see cref="SearchResultSource.SetFilters"/>, so it follows changes made elsewhere too.
/// </summary>
public sealed partial class FilterBarViewModel : ViewModelBase
{
    /// <summary>
    /// The ID of the media type filter the Images and Videos chips set.
    /// </summary>
    public const string MediaTypeFilterId = "media-type";

    /// <summary>
    /// The ID of the favorites filter (M3); its chip shows once a filter with this ID is available.
    /// </summary>
    public const string FavoritesFilterId = "favorite";

    private static readonly string[] ImageTypes = ["AnimatedImage", "Image"];
    private static readonly string[] VideoTypes = ["Video"];

    private readonly SearchResultSource source;
    private readonly FilterRegistry registry;
    private readonly Localizer localizer;
    private readonly QuickFilterViewModel all;
    private readonly QuickFilterViewModel images;
    private readonly QuickFilterViewModel videos;
    private readonly QuickFilterViewModel favorites;
    private readonly LibraryItemsSource? browse;
    private readonly ILibrarySession? session;
    private readonly SearchQuerySync? sync;

    // The state this panel set last and the one it showed last, to tell a state set from outside.
    private FilterState? ownState;
    private FilterState? shownState;
    private readonly ISettingsStore? settings;
    private readonly TimeProvider? clock;
    private readonly HashSet<FilterGroup> openGroups;
    private List<Task> optionLoads = [];
    private bool inCollection;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterBarViewModel"/> class.
    /// </summary>
    /// <param name="source">The search results the filters apply to.</param>
    /// <param name="registry">The registered filters.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="persistence">Keeps the filters across restarts (E10-S02-T03). The bar doesn't call it; taking it
    /// makes the container build it together with the filter UI, so it listens from the start.</param>
    /// <param name="browse">The browse scope, to hide the Collection filter inside an opened collection (E11-S02-T05), or
    /// <see langword="null"/> to never hide it.</param>
    /// <param name="session">The open library, whose changes reload the lists of collections (E11-S02-T05), or
    /// <see langword="null"/> for none.</param>
    /// <param name="settings">Where the open groups are remembered, if anywhere.</param>
    /// <param name="clock">The clock of delayed input, or <see langword="null"/> for the system's.</param>
    /// <param name="sync">Says which filters the search text sets, for the keyboard marker on their chips
    /// (E09-S10-T03), or <see langword="null"/> for no marker.</param>
    /// <param name="logger">Logs counts that failed, or <see langword="null"/>.</param>
    public FilterBarViewModel(
        SearchResultSource source,
        FilterRegistry registry,
        Localizer localizer,
        FilterStatePersistence? persistence = null,
        LibraryItemsSource? browse = null,
        ILibrarySession? session = null,
        SearchQuerySync? sync = null,
        ISettingsStore? settings = null,
        TimeProvider? clock = null,
        ILogger<FilterBarViewModel>? logger = null)
    {
        _ = persistence;
        this.sync = sync;
        this.settings = settings;
        this.clock = clock;
        openGroups = ParseGroups(settings?.Get(FilterSettings.OpenGroups) ?? FilterSettings.OpenGroups.Default);

        this.browse = browse;
        this.session = session;
        inCollection = browse?.Scope is CollectionScope;
        this.source = source;
        this.registry = registry;
        this.localizer = localizer;
        all = new QuickFilterViewModel(localizer.Get("Filter_Quick_All"), () => Apply(state => state.Remove(MediaTypeFilterId)));
        images = new QuickFilterViewModel(localizer.Get("Filter_Quick_Images"), () => Apply(state => state.Set(MediaTypeFilterId, new MultiSelectValue(ImageTypes))));
        videos = new QuickFilterViewModel(localizer.Get("Filter_Quick_Videos"), () => Apply(state => state.Set(MediaTypeFilterId, new MultiSelectValue(VideoTypes))));
        favorites = new QuickFilterViewModel(
            localizer.Get("Filter_Quick_Favorites"),
            () => Apply(state => state.Get(FavoritesFilterId) is BooleanValue { Value: true } ? state.Remove(FavoritesFilterId) : state.Set(FavoritesFilterId, new BooleanValue(true))));

        foreach (var filter in registry.All)
        {
            filter.AvailabilityChanged += (_, _) => UiDispatch.Post(Rebuild);
        }

        registry.CustomFieldsChanged += (_, _) => UiDispatch.Post(Rebuild);
        source.Changed += (_, _) => UiDispatch.Post(Sync);
        if (sync is not null)
        {
            sync.Changed += (_, _) => UpdateChips(source.Filters);
        }

        if (browse is not null)
        {
            browse.Changed += (_, _) => UiDispatch.Post(OnScopeChanged);
        }

        if (session is not null)
        {
            session.CurrentChanged += (_, _) => UiDispatch.Post(ReloadEntityOptions);
        }

        Counts = new FacetCountsLoader(source, Groups, clock ?? TimeProvider.System, logger);
        source.Changed += (_, _) => UiDispatch.Post(Counts.OnSourceChanged);
        Rebuild();
    }

    /// <summary>
    /// Gets what fetches the counts beside the flyout's values (E10-S06).
    /// </summary>
    public FacetCountsLoader Counts { get; }

    /// <summary>
    /// Gets a control for each available filter, in panel order.
    /// </summary>
    public ObservableCollection<FilterEditorViewModel> Editors { get; } = [];

    /// <summary>
    /// Gets the flyout's groups that have a control, in order (D1193).
    /// </summary>
    public ObservableCollection<FilterGroupViewModel> Groups { get; } = [];

    /// <summary>
    /// Gets the quick filter chips that apply now.
    /// </summary>
    public ObservableCollection<QuickFilterViewModel> QuickFilters { get; } = [];

    /// <summary>
    /// Gets a chip for each filter in force, in panel order (E10-S02-T02).
    /// </summary>
    public ObservableCollection<FilterChipViewModel> Chips { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the bar shows: there is a filter to set.
    /// </summary>
    public bool IsVisible => Editors.Count > 0;

    /// <summary>
    /// Gets the number of filters in force.
    /// </summary>
    [ObservableProperty]
    public partial int ActiveCount { get; private set; }

    /// <summary>
    /// Gets the text of the Filters button, with the number of filters in force.
    /// </summary>
    public string ButtonText => ActiveCount == 0 ? localizer.Get("Filter_Button") : localizer.Format("Filter_ButtonActive", ActiveCount);

    /// <summary>
    /// Gets a task that completes when the options of the multi-select filters are loaded.
    /// </summary>
    public Task OptionsLoaded => Task.WhenAll(optionLoads);

    /// <summary>
    /// Removes every filter in force (E10-S02-T02).
    /// </summary>
    [RelayCommand]
    public void ClearAll()
    {
        // Also throws away what was typed and not applied.
        foreach (var editor in Editors)
        {
            editor.Load(null);
        }

        SetOwnFilters(Editors.Aggregate(source.Filters.Remove(ItemListValue.FilterId), (state, editor) => state.Remove(editor.Id)));
    }

    partial void OnActiveCountChanged(int value) => OnPropertyChanged(nameof(ButtonText));

    private static bool Is(FilterState state, string id, IReadOnlyList<string> types) =>
        state.Get(id) is MultiSelectValue multi && multi.Values.SequenceEqual(types, StringComparer.Ordinal);

    private static HashSet<FilterGroup> ParseGroups(string names) =>
    [
        .. names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => Enum.TryParse<FilterGroup>(name, out var group) ? group : (FilterGroup?)null)
            .OfType<FilterGroup>(),
    ];

    private void OnGroupExpanded(FilterGroupViewModel group)
    {
        Counts.Update();

        var changed = group.IsExpanded ? openGroups.Add(group.Group) : openGroups.Remove(group.Group);
        if (!changed || settings is null)
        {
            return;
        }

        try
        {
            settings.SetValue(FilterSettings.OpenGroups, string.Join(',', openGroups.Order()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The group stays as it is until the app closes; the settings store has logged why.
        }
    }

    private void Apply(Func<FilterState, FilterState> change) => SetOwnFilters(change(source.Filters));

    private void SetOwnFilters(FilterState state)
    {
        ownState = state;
        source.SetFilters(state);
    }

    /// <summary>
    /// Loads the lists of filters whose values stand for things that can go away, such as collections, again (E11-S02-T05):
    /// when a collection is created, renamed, deleted or changes its count, and when a library opens. A value whose thing
    /// is gone drops out of the filter without a word.
    /// </summary>
    public void ReloadEntityOptions()
    {
        foreach (var editor in Editors.OfType<MultiSelectFilterViewModel>().Where(editor => editor.ValuesAreEntities))
        {
            optionLoads.Add(LoadOptionsAsync(editor));
        }
    }

    // Inside an opened collection the Collection filter is hidden, and a value of it would narrow the collection
    // without showing, so it is dropped on the way in (D700).
    private void OnScopeChanged()
    {
        var now = browse?.Scope is CollectionScope;
        if (now == inCollection)
        {
            return;
        }

        inCollection = now;
        if (now)
        {
            foreach (var filter in registry.Available.Where(filter => filter is IFilterOptions { ValuesAreEntities: true }))
            {
                if (source.Filters.Get(filter.Id) is not null)
                {
                    SetOwnFilters(source.Filters.Remove(filter.Id));
                }
            }
        }

        Rebuild();
    }

    private void OnEditorChanged(FilterEditorViewModel editor) => SetOwnFilters(source.Filters.Set(editor.Id, editor.Value));

    private void Rebuild()
    {
        foreach (var editor in Editors)
        {
            editor.ValueChanged -= OnEditorValueChanged;
            (editor as IDisposable)?.Dispose();
        }

        Editors.Clear();
        optionLoads = [];
        foreach (var filter in registry.Available)
        {
            if (inCollection && filter is IFilterOptions { ValuesAreEntities: true })
            {
                continue;
            }

            if (FilterEditorFactory.TryCreate(filter, localizer, clock) is not { } editor)
            {
                continue;
            }

            editor.ValueChanged += OnEditorValueChanged;
            if (editor is MultiSelectFilterViewModel multi)
            {
                optionLoads.Add(LoadOptionsAsync(multi));
            }

            if (editor is IFacetCountTarget counted)
            {
                counted.NamedValuesChanged += (_, _) => Counts.Update();
            }

            Editors.Add(editor);
        }

        Groups.Clear();
        foreach (var group in Editors.GroupBy(editor => editor.Definition.Group).OrderBy(group => group.Key))
        {
            var ordered = group.OrderBy(editor => editor.Definition.Order).ToList();
            Groups.Add(new FilterGroupViewModel(group.Key, ordered, localizer, openGroups.Contains(group.Key), OnGroupExpanded));
        }

        OnPropertyChanged(nameof(IsVisible));
        Sync();
        Counts.Reset();
    }

    private async Task LoadOptionsAsync(MultiSelectFilterViewModel editor)
    {
        try
        {
            await editor.LoadOptionsAsync().ConfigureAwait(true);
            editor.Load(source.Filters.Get(editor.Id));
            PruneMissing(editor);
            UpdateChips(source.Filters);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The check boxes stay empty; the other filters still work.
        }
    }

    // A deleted collection drops out of the filter silently; with no library open the list is empty for want of one, so
    // nothing is dropped then.
    private void PruneMissing(MultiSelectFilterViewModel editor)
    {
        if (!editor.ValuesAreEntities || !editor.OptionsLoaded || (session is not null && session.Current is null))
        {
            return;
        }

        if (source.Filters.Get(editor.Id) is MultiSelectValue current)
        {
            var offered = editor.OfferedValues.ToHashSet(StringComparer.Ordinal);
            var kept = current.Values.Where(value => MultiSelectFilterViewModel.IsOffered(value, offered)).ToList();
            if (kept.Count != current.Values.Count)
            {
                SetOwnFilters(kept.Count == 0 ? source.Filters.Remove(editor.Id) : source.Filters.Set(editor.Id, new MultiSelectValue(kept)));
            }
        }
    }

    private void OnEditorValueChanged(object? sender, EventArgs e)
    {
        if (sender is FilterEditorViewModel editor)
        {
            OnEditorChanged(editor);
        }
    }

    // Shows the active state in the controls and chips. A control whose value already matches is left alone, so text
    // being typed isn't rewritten.
    private void Sync()
    {
        var state = source.Filters;

        // Filters set from outside, such as a saved search, also drop what was typed into a box and not applied.
        var outside = shownState is not null && !ReferenceEquals(state, shownState) && !ReferenceEquals(state, ownState);
        shownState = state;
        foreach (var editor in Editors)
        {
            var value = state.Get(editor.Id);
            if (!Equals(editor.Value, value) || (outside && editor is RangeFilterViewModel or TextFilterViewModel))
            {
                editor.Load(value);
            }
        }

        ActiveCount = Editors.Count(editor => state.Get(editor.Id) is not null);
        foreach (var group in Groups)
        {
            group.SetCount = group.Editors.Count(editor => state.Get(editor.Id) is not null);
        }

        UpdateQuickFilters(state);
        UpdateChips(state);
    }

    /// <summary>
    /// Describes a filter state in the words of its chips ("Type: Video"), one text per chip, for the recent searches
    /// (E09-S08). A filter that isn't offered here (no longer registered) is left out.
    /// </summary>
    /// <param name="state">The filters.</param>
    /// <returns>The texts, in filter order.</returns>
    public IReadOnlyList<string> Describe(FilterState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var texts = new List<string>();
        foreach (var editor in Editors)
        {
            if (state.Get(editor.Id) is not { } value)
            {
                continue;
            }

            if (editor is MultiSelectFilterViewModel { ValuesAreEntities: true } entities)
            {
                texts.AddRange(entities.DescribeEach(value).Select(each => localizer.Format("Filter_Chip", editor.Title, each.Text)));
            }
            else
            {
                var text = editor.Describe(value);
                texts.Add(text.Length == 0 ? editor.Title : localizer.Format("Filter_Chip", editor.Title, text));
            }
        }

        return texts;
    }

    private void UpdateChips(FilterState state)
    {
        var chips = new List<FilterChipViewModel>();
        foreach (var editor in Editors)
        {
            var bar = FromSearchBar(editor.Id);
            if (state.Get(editor.Id) is { } selected && editor is MultiSelectFilterViewModel { ValuesAreEntities: true } entities)
            {
                // One chip per value, so each can go on its own: "Collection: Wedding ×" (D700).
                foreach (var (item, label) in entities.DescribeEach(selected))
                {
                    var rest = selected is MultiSelectValue multi ? multi.Values.Where(other => other != item).ToList() : [];
                    chips.Add(new FilterChipViewModel(
                        editor.Id,
                        localizer.Format("Filter_Chip", editor.Title, label),
                        localizer.Format("Filter_ChipRemove", label),
                        () => Apply(current => rest.Count == 0 ? current.Remove(editor.Id) : current.Set(editor.Id, new MultiSelectValue(rest))),
                        bar.Operators,
                        bar.Label));
                }
            }
            else if (state.Get(editor.Id) is { } value)
            {
                var text = editor.Describe(value);
                chips.Add(new FilterChipViewModel(
                    editor.Id,
                    text.Length == 0 ? editor.Title : localizer.Format("Filter_Chip", editor.Title, text),
                    localizer.Format("Filter_ChipRemove", editor.Title),
                    () => Apply(current => current.Remove(editor.Id)),
                    bar.Operators,
                    bar.Label));
            }
        }

        if (state.Get(ItemListValue.FilterId) is ItemListValue list)
        {
            chips.Add(new FilterChipViewModel(
                ItemListValue.FilterId,
                list.Label,
                localizer.Format("Filter_ChipRemove", list.Label),
                () => Apply(current => current.Remove(ItemListValue.FilterId))));
        }

        if (!chips.SequenceEqual(Chips))
        {
            Chips.Clear();
            foreach (var chip in chips)
            {
                Chips.Add(chip);
            }
        }
    }

    // The operators in the search text that set the filter, with the marker's tooltip; none when the panel set it.
    private (string? Operators, string? Label) FromSearchBar(string filterId) =>
        sync is not null && sync.OwnedFilters.Contains(filterId) && sync.DescribeOperators(filterId) is { } operators
            ? (operators, localizer.Format("Filter_FromSearchBar", operators))
            : (null, null);

    private void UpdateQuickFilters(FilterState state)
    {
        all.IsChecked = state.Get(MediaTypeFilterId) is null;
        images.IsChecked = Is(state, MediaTypeFilterId, ImageTypes);
        videos.IsChecked = Is(state, MediaTypeFilterId, VideoTypes);
        favorites.IsChecked = state.Get(FavoritesFilterId) is BooleanValue { Value: true };

        var wanted = new List<QuickFilterViewModel>();
        if (Editors.Any(editor => editor.Id == MediaTypeFilterId))
        {
            wanted.AddRange([all, images, videos]);
        }

        if (Editors.Any(editor => editor.Id == FavoritesFilterId && editor is YesNoFilterViewModel))
        {
            wanted.Add(favorites);
        }

        if (!wanted.SequenceEqual(QuickFilters))
        {
            QuickFilters.Clear();
            foreach (var chip in wanted)
            {
                QuickFilters.Add(chip);
            }
        }
    }
}
