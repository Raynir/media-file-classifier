using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Tags.GetTagOverview;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Tags page (E07-S05-T01): every tag of the library with its counts by source, searched, filtered, sorted and
/// ticked. It fills the main content area in place of the media browser. The list loads in the background and is read
/// again after the items changed, at most once a second.
/// </summary>
public sealed partial class TagsViewModel : ViewModelBase, IBrowserPage, IDisposable
{
    private static readonly TimeSpan SkeletonDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RefreshDelay = TimeSpan.FromSeconds(1);

    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly Localizer localizer;
    private readonly ITagItemsNavigator navigator;
    private readonly ISettingsStore? settings;
    private readonly ILogger logger;
    private readonly TagOperationMonitor? monitor;
    private readonly ITagDialogs? dialogs;
    private readonly IJobSystem? jobSystem;
    private readonly IJobProgress? jobs;
    private readonly UiTimer skeletonTimer;
    private readonly UiTimer refreshTimer;
    private readonly HashSet<TagName> ticked = [];
    private IReadOnlyList<TagRowViewModel> all = [];
    private IMediaItemRepository? watched;
    private int generation;
    private readonly INotificationService? notifications;
    private bool isLoaded;
    private bool isLoadRunning;
    private bool isStale;
    private bool isFiltering;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagsViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the queries.</param>
    /// <param name="session">The open library.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="navigator">Shows the items of a tag.</param>
    /// <param name="settings">Remembers the order, or <see langword="null"/>.</param>
    /// <param name="clock">The clock of the delays.</param>
    /// <param name="logger">Logs a list that couldn't be read.</param>
    /// <param name="monitor">Runs and follows the operations, or <see langword="null"/> for a list that changes nothing.</param>
    /// <param name="dialogs">Shows the dialogs.</param>
    /// <param name="jobSystem">Tells whether an import runs.</param>
    /// <param name="jobs">Tells when to look again.</param>
    /// <param name="notifications">Says when a rule was removed, or <see langword="null"/>.</param>
    public TagsViewModel(
        ISender sender,
        ILibrarySession session,
        Localizer localizer,
        ITagItemsNavigator navigator,
        ISettingsStore? settings = null,
        TimeProvider? clock = null,
        ILogger<TagsViewModel>? logger = null,
        TagOperationMonitor? monitor = null,
        ITagDialogs? dialogs = null,
        IJobSystem? jobSystem = null,
        IJobProgress? jobs = null,
        INotificationService? notifications = null)
    {
        this.monitor = monitor;
        this.dialogs = dialogs;
        this.jobSystem = jobSystem;
        this.jobs = jobs;
        ArgumentNullException.ThrowIfNull(localizer);
        this.sender = sender;
        this.session = session;
        this.localizer = localizer;
        this.navigator = navigator;
        this.settings = settings;
        this.logger = logger ?? (ILogger)NullLogger.Instance;
        skeletonTimer = new UiTimer(clock ?? TimeProvider.System, SkeletonDelay);
        skeletonTimer.Tick += (_, _) => ShowSkeleton();
        refreshTimer = new UiTimer(clock ?? TimeProvider.System, RefreshDelay);
        refreshTimer.Tick += (_, _) => Refresh();

        Sort = TagSort.MostUsed;
        SourceOptions =
        [
            .. Enum.GetValues<TagSourceFilter>().Select(value => new TagSourceOption(value, localizer.Get($"Tags_Source_{value}"))),
        ];
        SelectedSource = SourceOptions[0];
        SortOptions =
        [
            new(TagSort.MostUsed, localizer.Get("Tags_Sort_MostUsed")),
            new(new TagSort(TagColumn.Items, Descending: false), localizer.Get("Tags_Sort_LeastUsed")),
            new(new TagSort(TagColumn.Name, Descending: false), localizer.Get("Tags_Sort_NameAscending")),
            new(new TagSort(TagColumn.Name, Descending: true), localizer.Get("Tags_Sort_NameDescending")),
        ];
        SearchText = string.Empty;
        NothingFoundText = string.Empty;
        SelectionText = string.Empty;
        ResultText = string.Empty;
        SortPlaceholder = string.Empty;
        SelectedSort = SortOptions[0];
        TagsTabText = localizer.Get("Tags_Tab_Tags");
        RulesTabText = localizer.Get("Tags_Tab_Rules");
        this.notifications = notifications;
        Rules = new TagRulesViewModel(sender, session, localizer, LoadedUsagesAsync, notifications, dialogs, monitor, this.logger);
        Rules.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TagRulesViewModel.Count))
            {
                RulesTabText = Rules.Count is { } count
                    ? localizer.Format("Tags_Tab_RulesCount", Format.Number(count))
                    : localizer.Get("Tags_Tab_Rules");
            }
        };
        Changes = new TagChangesViewModel(localizer, monitor, clock, sender, logger);
    }

    /// <summary>Raised before the list is replaced by a newer read of it, so the view can keep its position.</summary>
    public event EventHandler? RowsRefreshing;

    /// <summary>Raised after <see cref="RowsRefreshing"/>, once the new list is in place.</summary>
    public event EventHandler? RowsRefreshed;

    /// <summary>Gets the choices of the Source box.</summary>
    public IReadOnlyList<TagSourceOption> SourceOptions { get; }

    /// <summary>Gets the choices of the Sort box.</summary>
    public IReadOnlyList<TagSortOption> SortOptions { get; }

    /// <summary>Gets the tags shown, searched, filtered and in order.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TagRowViewModel> Rows { get; private set; } = [];

    /// <summary>Gets or sets the row with the keyboard focus.</summary>
    [ObservableProperty]
    public partial TagRowViewModel? CurrentRow { get; set; }

    /// <summary>Gets or sets what to find.</summary>
    [ObservableProperty]
    public partial string SearchText { get; set; }

    /// <summary>Gets or sets the source filter.</summary>
    [ObservableProperty]
    public partial TagSourceOption SelectedSource { get; set; }

    /// <summary>Gets or sets the entry of the Sort box; <see langword="null"/> when a column header chose another order.</summary>
    [ObservableProperty]
    public partial TagSortOption? SelectedSort { get; set; }

    /// <summary>Gets or sets the tab shown, one of <see cref="TagPageTab"/>.</summary>
    [ObservableProperty]
    public partial int SelectedTab { get; set; }

    /// <summary>Gets the Tags tab's header.</summary>
    [ObservableProperty]
    public partial string TagsTabText { get; private set; }

    /// <summary>Gets the Rules tab's header.</summary>
    [ObservableProperty]
    public partial string RulesTabText { get; private set; }

    /// <summary>Gets the Rules tab.</summary>
    public TagRulesViewModel Rules { get; }

    /// <summary>Gets the Changes tab.</summary>
    public TagChangesViewModel Changes { get; }

    /// <summary>Gets the order.</summary>
    [ObservableProperty]
    public partial TagSort Sort { get; private set; }

    /// <summary>Gets what the Sort box says when none of its entries is the order.</summary>
    [ObservableProperty]
    public partial string SortPlaceholder { get; private set; }

    /// <summary>Gets a value indicating whether skeleton rows stand in for the list.</summary>
    [ObservableProperty]
    public partial bool ShowsSkeleton { get; private set; }

    /// <summary>Gets a value indicating whether the list couldn't be read.</summary>
    [ObservableProperty]
    public partial bool HasFailed { get; private set; }

    /// <summary>Gets a value indicating whether the library has no tags.</summary>
    [ObservableProperty]
    public partial bool HasNoTags { get; private set; }

    /// <summary>Gets a value indicating whether no tag passes the search and filter.</summary>
    [ObservableProperty]
    public partial bool IsNothingFound { get; private set; }

    /// <summary>Gets what says that nothing was found.</summary>
    [ObservableProperty]
    public partial string NothingFoundText { get; private set; }

    /// <summary>Gets a value indicating whether the list and its headers are shown.</summary>
    [ObservableProperty]
    public partial bool ShowsList { get; private set; }

    /// <summary>Gets the number of tags found, for screen readers.</summary>
    [ObservableProperty]
    public partial string ResultText { get; private set; }

    /// <summary>Gets a value indicating whether a tag is ticked.</summary>
    [ObservableProperty]
    public partial bool HasSelection { get; private set; }

    /// <summary>Gets a value indicating whether exactly one tag is ticked.</summary>
    [ObservableProperty]
    public partial bool IsSingleSelection { get; private set; }

    /// <summary>Gets a value indicating whether several tags are ticked.</summary>
    [ObservableProperty]
    public partial bool IsMultiSelection { get; private set; }

    /// <summary>Gets what the selection bar says.</summary>
    [ObservableProperty]
    public partial string SelectionText { get; private set; }

    /// <summary>Gets the ticked tags.</summary>
    public IReadOnlyCollection<TagName> Ticked => ticked;

    /// <summary>
    /// Loads the list and starts following the library's items. Call it when the page is shown.
    /// </summary>
    /// <returns>A task that completes when the list is loaded.</returns>
    public Task ActivateAsync()
    {
        Watch();
        FollowOperations();
        ApplySort(TagSort.Parse(settings?.IsAvailable(SettingScope.Library) == true ? settings.Get(KnownSettings.TagsSort) : null), store: false);
        _ = Rules.LoadAsync();
        Changes.Show();
        ChangesLoading = Changes.ReloadAsync();
        return LoadAsync();
    }

    /// <summary>
    /// Raised when the page is asked to show its newest change, which takes the focus.
    /// </summary>
    public event EventHandler? ChangesFocusRequested;

    /// <summary>
    /// Goes to the Changes tab and its newest change.
    /// </summary>
    public void ShowChanges()
    {
        SelectedTab = TagPageTab.Changes;
        ChangesFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Gets the last read of the Changes tab, for tests.
    /// </summary>
    public Task ChangesLoading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Reads the Changes tab again when it is shown: call it when the window comes back to the front, since the history
    /// can be cleared from the settings meanwhile.
    /// </summary>
    public void RefreshShownChanges()
    {
        if (SelectedTab == TagPageTab.Changes)
        {
            ChangesLoading = Changes.ReloadAsync();
        }
    }

    /// <summary>
    /// Reads the list and the changes again after history entries were deleted, if the page is shown.
    /// </summary>
    public void ReloadAfterHistoryRemoved()
    {
        if (watched is null)
        {
            return;
        }

        Refresh();
        ChangesLoading = Changes.ReloadAsync();
    }

    partial void OnSelectedTabChanged(int value) => RefreshShownChanges();

    /// <summary>
    /// Stops following the library and forgets the list. Call it when the page is replaced.
    /// </summary>
    public void Deactivate()
    {
        SelectedTab = TagPageTab.Tags;
        Reset();
    }

    // Also run when the library changes under the page, where the tab stays.
    private void Reset()
    {
        if (watched is not null)
        {
            watched.Changed -= OnItemsChanged;
            watched = null;
        }

        UnfollowOperations();
        generation++;
        skeletonTimer.Stop();
        refreshTimer.Stop();
        isLoaded = false;
        isLoadRunning = false;
        isStale = false;
        ticked.Clear();
        all = [];
        CurrentRow = null;
        SearchText = string.Empty;
        SelectedSource = SourceOptions[0];
        HasFailed = false;
        ShowsSkeleton = false;
        Filter();
        TagsTabText = localizer.Get("Tags_Tab_Tags");
        Rules.Reset();
        Changes.Show();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Deactivate();
        skeletonTimer.Dispose();
        refreshTimer.Dispose();
    }

    /// <summary>
    /// Sorts by a column; a second time the other way round. Counts start with the largest, names with A.
    /// </summary>
    /// <param name="column">The column.</param>
    [RelayCommand]
    public void SortByColumn(TagColumn column) =>
        ApplySort(new TagSort(column, Sort.Column == column ? !Sort.Descending : column != TagColumn.Name), store: true);

    /// <summary>
    /// Ticks or unticks every tag shown.
    /// </summary>
    /// <param name="value">Whether to tick them.</param>
    public void TickShown(bool value)
    {
        isFiltering = true;
        foreach (var row in Rows)
        {
            row.IsTicked = value;
            if (value)
            {
                ticked.Add(row.Tag);
            }
            else
            {
                ticked.Remove(row.Tag);
            }
        }

        isFiltering = false;
        UpdateSelection();
    }

    /// <summary>
    /// Shows the items of a tag.
    /// </summary>
    /// <param name="row">The tag's row, or <see langword="null"/> for the one ticked tag.</param>
    [RelayCommand]
    public void ShowItems(TagRowViewModel? row)
    {
        var tag = row?.Tag ?? (ticked.Count == 1 ? ticked.First() : null);
        if (tag is { } shown)
        {
            navigator.ShowItems(shown);
        }
    }

    /// <summary>
    /// Unticks every tag.
    /// </summary>
    [RelayCommand]
    public void ClearSelection()
    {
        isFiltering = true;
        foreach (var row in all)
        {
            row.IsTicked = false;
        }

        ticked.Clear();
        isFiltering = false;
        UpdateSelection();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        SelectedSource = SourceOptions[0];
    }

    [RelayCommand]
    private Task RetryAsync() => LoadAsync();

    partial void OnSearchTextChanged(string value) => Filter();

    partial void OnSelectedSourceChanged(TagSourceOption value) => Filter();

    partial void OnSelectedSortChanged(TagSortOption? value)
    {
        if (value is not null && value.Value != Sort)
        {
            ApplySort(value.Value, store: true);
        }
    }

    private void ApplySort(TagSort sort, bool store)
    {
        Sort = sort;
        SortPlaceholder = localizer.Get($"Tags_Column_{sort.Column}");
        SelectedSort = SortOptions.FirstOrDefault(option => option.Value == sort);
        if (store && settings?.IsAvailable(SettingScope.Library) == true)
        {
            settings.SetValue(KnownSettings.TagsSort, sort.Store());
        }

        Filter();
    }

    private async Task LoadAsync()
    {
        if (isLoadRunning)
        {
            isStale = true;
            return;
        }

        var current = generation;
        isLoadRunning = true;
        isStale = false;
        HasFailed = false;
        if (!isLoaded)
        {
            Filter();
            skeletonTimer.Stop();
            skeletonTimer.Start();
        }

        IReadOnlyList<TagUsage>? usages = null;
        try
        {
            // SQLite answers on the calling thread, and the overview of a large library takes most of a second.
            usages = await Task.Run(() => sender.Send(new GetTagOverviewQuery())).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogLoadFailed(logger, exception);
        }

        if (current != generation)
        {
            return;
        }

        isLoadRunning = false;
        skeletonTimer.Stop();
        ShowsSkeleton = false;
        if (usages is null)
        {
            HasFailed = !isLoaded;
            Filter();
        }
        else
        {
            Show(usages);
        }

        if (isStale)
        {
            ScheduleRefresh();
        }
    }

    private void Show(IReadOnlyList<TagUsage> usages)
    {
        var names = usages.Select(usage => usage.Tag).ToHashSet();
        ticked.IntersectWith(names);
        var currentTag = CurrentRow?.Tag;
        if (isLoaded)
        {
            RowsRefreshing?.Invoke(this, EventArgs.Empty);
        }

        var refreshed = isLoaded;
        isLoaded = true;
        all = [.. usages.Select(usage => new TagRowViewModel(usage, localizer, ticked.Contains(usage.Tag), OnTicked))];
        TagsTabText = localizer.Format("Tags_Tab_TagsCount", Format.Number(all.Count));
        foreach (var row in all)
        {
            row.IsBusy = monitor?.Busy.Contains(row.Tag) == true;
        }

        Filter();
        if (currentTag is { } tag)
        {
            CurrentRow = Rows.FirstOrDefault(row => row.Tag == tag);
        }

        if (refreshed)
        {
            RowsRefreshed?.Invoke(this, EventArgs.Empty);
        }

        // Once the operation is over, the focus goes to the kept tag, or to the row after a deleted one (design 9).
        if (focusAfter is { } wanted && monitor?.Running is null && all.Any(row => row.Tag == wanted))
        {
            focusAfter = null;
            if (Rows.FirstOrDefault(row => row.Tag == wanted) is { } focused)
            {
                CurrentRow = focused;
                RowFocusRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void Filter()
    {
        var text = SearchText?.Trim() ?? string.Empty;
        var source = SelectedSource?.Value ?? TagSourceFilter.All;
        var currentTag = CurrentRow?.Tag;
        Rows = Order(all.Where(row => row.Passes(source) && row.Matches(text)));
        if (currentTag is { } tag)
        {
            CurrentRow = Rows.FirstOrDefault(row => row.Tag == tag);
        }

        HasNoTags = isLoaded && all.Count == 0;
        IsNothingFound = isLoaded && all.Count > 0 && Rows.Count == 0;
        ShowsList = isLoaded && Rows.Count > 0;
        NothingFoundText = localizer.Format("Tags_NothingFound", text.Length > 0 ? text : SelectedSource?.Label ?? string.Empty);
        ResultText = !isLoaded ? string.Empty
            : Rows.Count == 1 ? localizer.Get("Tags_Found_One")
            : localizer.Format("Tags_Found", Format.Number(Rows.Count));
        UpdateSelection();
    }

    private IReadOnlyList<TagRowViewModel> Order(IEnumerable<TagRowViewModel> rows)
    {
        var names = StringComparer.CurrentCultureIgnoreCase;
        if (Sort.Column == TagColumn.Name)
        {
            return [.. Sort.Descending ? rows.OrderByDescending(row => row.Name, names) : rows.OrderBy(row => row.Name, names)];
        }

        Func<TagRowViewModel, int> count = Sort.Column switch
        {
            TagColumn.Ai => row => row.Usage.Counts.FromAi,
            TagColumn.Yours => row => row.Usage.Counts.FromUser,
            TagColumn.File => row => row.Usage.Counts.FromFile,
            _ => row => row.Usage.Counts.Items,
        };
        var ordered = Sort.Descending ? rows.OrderByDescending(count) : rows.OrderBy(count);
        return [.. ordered.ThenBy(row => row.Name, names)];
    }

    private void OnTicked(TagRowViewModel row)
    {
        if (isFiltering)
        {
            return;
        }

        if (row.IsTicked)
        {
            ticked.Add(row.Tag);
        }
        else
        {
            ticked.Remove(row.Tag);
        }

        UpdateSelection();
    }

    private void UpdateSelection()
    {
        HasSelection = ticked.Count > 0;
        IsSingleSelection = ticked.Count == 1;
        var hidden = ticked.Count == 0 ? 0 : ticked.Count - Rows.Count(row => row.IsTicked);
        SelectionText = ticked.Count == 0 ? string.Empty
            : hidden > 0 ? localizer.Format("Tags_Selected_Hidden", Format.Number(ticked.Count), Format.Number(hidden))
            : ticked.Count == 1 ? localizer.Get("Tags_Selected_One")
            : localizer.Format("Tags_Selected", Format.Number(ticked.Count));
        IsMultiSelection = ticked.Count > 1;
        NotifyActions();
    }

    private void ShowSkeleton()
    {
        skeletonTimer.Stop();
        ShowsSkeleton = isLoadRunning && !isLoaded;
    }

    private void Watch()
    {
        var items = session.Current?.Items;
        if (ReferenceEquals(items, watched))
        {
            return;
        }

        Reset();
        watched = items;
        if (watched is not null)
        {
            watched.Changed += OnItemsChanged;
        }
    }

    // Raised on any thread, often many times in a row.
    private void OnItemsChanged(object? sender, EventArgs e) => UiDispatch.Post(ScheduleRefresh);

    private void ScheduleRefresh()
    {
        if (watched is not null && !refreshTimer.IsEnabled)
        {
            refreshTimer.Start();
        }
    }

    private void Refresh()
    {
        refreshTimer.Stop();
        _ = LoadAsync();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the tags")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
