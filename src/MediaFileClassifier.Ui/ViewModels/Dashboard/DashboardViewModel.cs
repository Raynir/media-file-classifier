using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Dashboard;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Activity.GetActivityPage;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Libraries.GetIndexedFolders;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Dashboard;

/// <summary>
/// The dashboard (E15-S05): the open library's figures in fixed tiles, and what needs attention (D1358). It fills the
/// main content area in place of the media browser. What it shows comes from <see cref="IDashboardContributor"/>s; the
/// dashboard loads each of their elements while the page is visible, limits how often, and shows which ones failed.
/// Use it on the UI thread.
/// </summary>
public sealed partial class DashboardViewModel : ViewModelBase, IBrowserPage, IDisposable
{
    private static readonly TimeSpan PlaceholderDelay = TimeSpan.FromMilliseconds(200);

    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly Localizer localizer;
    private readonly ShellRegions regions;
    private readonly ShellLayout layout;
    private readonly DashboardSearchWatcher? search;
    private readonly IJobProgress? jobs;
    private readonly CommandRegistry? commands;
    private readonly TimeProvider clock;
    private readonly ILogger logger;
    private readonly List<DashboardRefresher> refreshers = [];
    private readonly List<AttentionRow> rows = [];
    private readonly Check hasFolders;
    private readonly Check isFirstImport;
    private readonly UiTimer placeholderTimer;
    private IOpenLibrary? library;
    private IMediaItemRepository? items;
    private IDuplicateGroupRepository? duplicates;
    private IAnalyzerStateRepository? analysis;
    private bool isActive;
    private bool isWindowVisible = true;
    private bool isRunning;
    private int changePosted;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardViewModel"/> class.
    /// </summary>
    /// <param name="contributors">Add the tiles, rows and parts.</param>
    /// <param name="sender">Sends the queries of the page's own states.</param>
    /// <param name="session">The open library.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="regions">Tells whether the page is in the main content area.</param>
    /// <param name="layout">Holds the details drawer, which closes when the page opens.</param>
    /// <param name="clock">Times the refresh.</param>
    /// <param name="search">Opens the browser when the user searches, or <see langword="null"/>.</param>
    /// <param name="jobs">Tells whether an import runs, or <see langword="null"/>.</param>
    /// <param name="commands">Holds the command that adds a folder, or <see langword="null"/>.</param>
    /// <param name="logger">Logs figures that couldn't be read.</param>
    /// <param name="link">The way back from what a click opened, or <see langword="null"/>.</param>
    public DashboardViewModel(
        IEnumerable<IDashboardContributor> contributors,
        ISender sender,
        ILibrarySession session,
        Localizer localizer,
        ShellRegions regions,
        ShellLayout layout,
        TimeProvider clock,
        DashboardSearchWatcher? search = null,
        IJobProgress? jobs = null,
        CommandRegistry? commands = null,
        ILogger<DashboardViewModel>? logger = null,
        DashboardLink? link = null)
    {
        if (link is not null)
        {
            link.GoingBack += (_, _) => ReturnTo = LastClicked;
        }

        ArgumentNullException.ThrowIfNull(contributors);
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(session);

        this.sender = sender;
        this.session = session;
        this.localizer = localizer;
        this.regions = regions;
        this.layout = layout;
        this.clock = clock;
        this.search = search;
        this.jobs = jobs;
        this.commands = commands;
        this.logger = logger ?? NullLogger<DashboardViewModel>.Instance;
        placeholderTimer = new UiTimer(clock, PlaceholderDelay);
        placeholderTimer.Tick += (_, _) => ShowPlaceholders();
        hasFolders = new Check("dashboard.folders", HasFoldersAsync)
        {
            FollowsItems = false,
            Follow = ask => this.session.Current?.Folders is { } folders
                ? new EventFollow(handler => folders.Changed += handler, handler => folders.Changed -= handler, ask)
                : new EventFollow(_ => { }, _ => { }, ask),
        };
        isFirstImport = new Check("dashboard.first-import", IsFirstImportRunningAsync) { FollowsItems = false, Follow = FollowImports };
        Attach(hasFolders);
        Attach(isFirstImport);
        foreach (var contributor in contributors)
        {
            contributor.Register(this);
        }

        regions.PropertyChanged += OnRegionsChanged;
        session.CurrentChanged += OnLibraryChanged;
        localizer.Changed += OnLanguageChanged;
    }

    /// <summary>
    /// Raised before a row leaves <see cref="AttentionRows"/>, so the view can move the keyboard focus to the next one.
    /// </summary>
    public event EventHandler<AttentionRow>? RowLeaving;

    /// <summary>
    /// Gets the tiles under "Your library", in order.
    /// </summary>
    public ObservableCollection<DashboardTile> Tiles { get; } = [];

    /// <summary>
    /// Gets the parts between the tiles and "Needs attention", in order.
    /// </summary>
    public ObservableCollection<DashboardPart> MiddleParts { get; } = [];

    /// <summary>
    /// Gets the parts after "Needs attention", in order.
    /// </summary>
    public ObservableCollection<DashboardPart> EndParts { get; } = [];

    /// <summary>
    /// Gets the rows that have something to show, in order.
    /// </summary>
    public ObservableCollection<AttentionRow> AttentionRows { get; } = [];

    /// <summary>
    /// Gets the open library's name.
    /// </summary>
    [ObservableProperty]
    public partial string LibraryName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the library has no folders, so the page offers to add one instead of the figures.
    /// </summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the tiles and the other parts show.
    /// </summary>
    [ObservableProperty]
    public partial bool IsContentShown { get; private set; }

    /// <summary>
    /// Gets a value indicating whether "Needs attention" shows: rows, or that there is nothing.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAttentionShown { get; private set; }

    /// <summary>
    /// Gets a value indicating whether every row was read and has nothing to say.
    /// </summary>
    [ObservableProperty]
    public partial bool NothingNeedsAttention { get; private set; }

    /// <inheritdoc />
    public bool HasDetails => false;

    /// <summary>
    /// Gets a task that completes when every element was read once since the page was last shown.
    /// </summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets or sets what was clicked on the page last. The view sets it.
    /// </summary>
    public DashboardOrigin? LastClicked { get; set; }

    /// <summary>
    /// Gets or sets what gets the focus when the page shows again through "‹ Dashboard", or <see langword="null"/>. The
    /// view clears it.
    /// </summary>
    public DashboardOrigin? ReturnTo { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the window can be seen: not minimised or in the notification area. The
    /// view sets it.
    /// </summary>
    public bool IsWindowVisible
    {
        get => isWindowVisible;
        set
        {
            isWindowVisible = value;
            _ = UpdateRunning();
        }
    }

    /// <summary>
    /// Gets a value indicating whether the page can add a folder.
    /// </summary>
    public bool CanAddFolder => commands?.TryGet(LibraryCommands.AddFolder, out var command) == true && command.IsVisible;

    /// <summary>
    /// Adds a tile at its place.
    /// </summary>
    /// <param name="tile">The tile.</param>
    /// <returns>The same tile.</returns>
    public DashboardTile Add(DashboardTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        Attach(tile);
        Tiles.Insert(Tiles.Count(existing => existing.Order <= tile.Order), tile);
        return tile;
    }

    /// <summary>
    /// Adds an attention row, which shows at its place once it has something to say.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <returns>The same row.</returns>
    public AttentionRow Add(AttentionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Attach(row);
        rows.Insert(rows.Count(existing => existing.Order <= row.Order), row);
        return row;
    }

    /// <summary>
    /// Adds a part at its place.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <returns>The same part.</returns>
    public DashboardPart Add(DashboardPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        Attach(part);
        var parts = part.Place == DashboardPlace.Middle ? MiddleParts : EndParts;
        parts.Insert(parts.Count(existing => existing.Order <= part.Order), part);
        return part;
    }

    /// <summary>
    /// Starts following the open library and loads the figures. Shown already, it only loads them again.
    /// </summary>
    /// <returns>A task that completes when every element was read once.</returns>
    public Task ActivateAsync()
    {
        // The drawer would stay open behind the page, which has no details (MFC-216).
        layout.Details.IsDrawerOpen = false;
        if (isActive && isRunning && ReferenceEquals(library, session.Current))
        {
            RequestAll(all: true);
            return Task.CompletedTask;
        }

        isActive = true;
        return Restart();
    }

    /// <inheritdoc />
    public void Deactivate()
    {
        isActive = false;
        _ = UpdateRunning();
        Clear();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        regions.PropertyChanged -= OnRegionsChanged;
        session.CurrentChanged -= OnLibraryChanged;
        localizer.Changed -= OnLanguageChanged;
        Deactivate();
        foreach (var refresher in refreshers)
        {
            refresher.Dispose();
        }

        placeholderTimer.Dispose();
    }

    [RelayCommand]
    private Task AddFolderAsync() =>
        commands?.TryGet(LibraryCommands.AddFolder, out var command) == true ? command.ExecuteAsync() : Task.CompletedTask;

    private void Attach(DashboardElement element)
    {
        if (refreshers.Any(existing => existing.Element.Id == element.Id))
        {
            throw new InvalidOperationException($"A dashboard element with the ID '{element.Id}' is already registered.");
        }

        Localize(element);
        refreshers.Add(new DashboardRefresher(element, clock, logger, UpdateSections));
    }

    private void Localize(DashboardElement element)
    {
        element.Title = element.TitleKey.Length == 0 ? string.Empty : localizer.Get(element.TitleKey);
        element.TryAgainName = localizer.Format("Dashboard_TryAgain_Name", element.Title);
        switch (element)
        {
            case DashboardTile tile:
                tile.Opens = localizer.Get(tile.OpensKey);
                break;
            case AttentionRow row:
                row.Opens = localizer.Get(row.OpensKey);
                row.SeverityName = localizer.Get($"Notifications_Name_{row.Severity}");
                break;
            case DashboardPart { LinkKey: { } link } part:
                part.Link = localizer.Get(link);
                break;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var refresher in refreshers)
        {
            Localize(refresher.Element);
        }

        RequestAll(all: true);
    }

    // Another library opened under the page, or it closed. It may have opened on a background thread.
    private void OnLibraryChanged(object? sender, EventArgs e) => UiDispatch.Post(() =>
    {
        if (isActive && !ReferenceEquals(library, session.Current))
        {
            _ = Restart();
        }
    });

    // A comparison or the opening message can cover the page without leaving it.
    private void OnRegionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellRegions.Browser))
        {
            _ = UpdateRunning();
        }
    }

    private Task Restart()
    {
        Stop();
        Clear();
        library = session.Current;
        LibraryName = library?.Library.Name ?? string.Empty;
        return UpdateRunning();
    }

    private void Clear()
    {
        library = null;
        foreach (var refresher in refreshers)
        {
            refresher.Element.Reset();
        }

        UpdateSections();
    }

    // Loads only while the page can be seen.
    private Task UpdateRunning()
    {
        var shouldRun = isActive && IsWindowVisible && library is not null && ReferenceEquals(regions.Browser, this);
        if (shouldRun == isRunning)
        {
            return Task.CompletedTask;
        }

        if (!shouldRun)
        {
            Stop();
            return Task.CompletedTask;
        }

        isRunning = true;
        items = library!.Items;
        duplicates = library.Duplicates;
        analysis = library.AnalyzerStates;
        items.Changed += OnItemsChanged;
        duplicates.Changed += OnItemsChanged;
        analysis.Changed += OnItemsChanged;
        search?.Start();
        placeholderTimer.Start();
        Loaded = Task.WhenAll(refreshers.ConvertAll(refresher => refresher.StartAsync()));
        return Loaded;
    }

    private void Stop()
    {
        isRunning = false;
        if (items is not null)
        {
            items.Changed -= OnItemsChanged;
            duplicates!.Changed -= OnItemsChanged;
            analysis!.Changed -= OnItemsChanged;
            items = null;
        }

        search?.Stop();
        placeholderTimer.Stop();
        foreach (var refresher in refreshers)
        {
            refresher.Stop();
        }
    }

    // Raised on the writing thread, often during an import: one post at a time is enough.
    private void OnItemsChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref changePosted, 1) == 0)
        {
            UiDispatch.Post(() =>
            {
                Volatile.Write(ref changePosted, 0);
                RequestAll(all: false);
            });
        }
    }

    private void RequestAll(bool all)
    {
        foreach (var refresher in refreshers.Where(refresher => all || refresher.Element.FollowsItems))
        {
            refresher.Request();
        }
    }

    private void ShowPlaceholders()
    {
        placeholderTimer.Stop();
        foreach (var refresher in refreshers.Where(refresher => refresher.Element.State == DashboardElementState.Loading))
        {
            refresher.Element.ShowsPlaceholder = true;
        }

        UpdateSections();
    }

    // Which sections show follows from the page's own checks and the rows.
    private void UpdateSections()
    {
        IsEmpty = hasFolders is { IsLoaded: true, Value: false };
        IsContentShown = library is not null && !IsEmpty && (hasFolders.State != DashboardElementState.Loading || hasFolders.ShowsPlaceholder);
        var isFirst = isFirstImport.Value;
        for (var i = 0; i < AttentionRows.Count;)
        {
            if (IsShown(AttentionRows[i], isFirst))
            {
                i++;
                continue;
            }

            RowLeaving?.Invoke(this, AttentionRows[i]);
            AttentionRows.RemoveAt(i);
        }

        foreach (var row in rows.Where(row => IsShown(row, isFirst) && !AttentionRows.Contains(row)))
        {
            AttentionRows.Insert(AttentionRows.Count(shown => rows.IndexOf(shown) < rows.IndexOf(row)), row);
        }

        NothingNeedsAttention = AttentionRows.Count == 0 && !isFirst
            && isFirstImport.State != DashboardElementState.Loading && rows.TrueForAll(row => row.IsLoaded);
        IsAttentionShown = NothingNeedsAttention || AttentionRows.Count > 0;
    }

    // Until it's known whether the first import runs, the rows that it hides wait.
    private bool IsShown(AttentionRow row, bool isFirst) =>
        row.HasSomething && (row.ShowsDuringFirstImport || (!isFirst && isFirstImport.State != DashboardElementState.Loading));

    private async Task<bool> HasFoldersAsync(CancellationToken cancellationToken) =>
        (await sender.Send(new GetIndexedFoldersQuery(), cancellationToken)).Count > 0;

    // The first import: one runs, and the library's activity log has none that finished.
    private async Task<bool> IsFirstImportRunningAsync(CancellationToken cancellationToken) =>
        IsImportRunning()
        && (await sender.Send(new GetActivityPageQuery(new ActivityFilter([ActivityEventType.Import]), 0, 1), cancellationToken)).Total == 0;

    private bool IsImportRunning() => jobs?.Current.Jobs.Any(job => job.Type == ImportStages.ImportJob) == true;

    // The progress changes many times a second; only the start and the end of the imports matter.
    private EventFollow FollowImports(Action ask)
    {
        var wasRunning = IsImportRunning();
        return new EventFollow(
            handler =>
            {
                if (jobs is not null)
                {
                    jobs.Changed += handler;
                }
            },
            handler =>
            {
                if (jobs is not null)
                {
                    jobs.Changed -= handler;
                }
            },
            () =>
            {
                if (IsImportRunning() is var running && running != wasRunning)
                {
                    wasRunning = running;
                    ask();
                }
            });
    }

    // Something the page itself has to know. It loads like a tile's figures but has no place on the page.
    private sealed class Check(string id, Func<CancellationToken, Task<bool>> load) : DashboardElement(id, string.Empty, 0)
    {
        public bool Value { get; private set; }

        internal override async Task<Action> LoadAsync(CancellationToken cancellationToken)
        {
            var value = await load(cancellationToken);
            return () => Value = value;
        }

        internal override void Reset()
        {
            base.Reset();
            Value = false;
        }
    }
}
