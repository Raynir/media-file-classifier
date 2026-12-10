using System.Collections.ObjectModel;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.SavedSearches.CountSavedSearch;
using MediaFileClassifier.UseCases.SavedSearches.GetSavedSearches;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.SavedSearches;

/// <summary>
/// The Saved searches section of the navigation panel (E09-S09-T03): the saved searches A–Z after Collections, each with
/// the number of items it finds now. Picking an entry shows the media browser over the whole library and runs the search
/// again (DNEW-5); picking another entry forgets it, so the star in the search box is no longer tied to it. The context menu
/// has Open, Rename… (F2), Update with current search (only on the opened entry) and Delete… (Delete).
/// </summary>
/// <remarks>
/// Counts (DNEW-6): a text search is counted with the same search as opening it, one result and no matched fields. The
/// first refresh of a library counts at once; later ones, after items or saved searches changed, count 3 seconds after the
/// last change. The searches run on the thread pool, one after another, and a newer change cancels a run that is under
/// way. Image and "find similar" searches rank the whole library with no cut (D277, D279), so they have no count.
/// </remarks>
public sealed class SavedSearchNavigation : INavigationContributor, IDisposable
{
    /// <summary>The section key.</summary>
    public const string SectionKey = "saved-searches";

    /// <summary>
    /// How long after the last change the counts are run again.
    /// </summary>
    public static readonly TimeSpan RecountDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Whether the navigation panel shows how many items each saved search finds (DNEW-6): app-wide, on by default.
    /// </summary>
    public static readonly BooleanSetting ShowCounts = new(
        "search.savedSearchCounts", SettingScope.App, SettingCategories.General, "Setting_ShowSavedSearchCounts", defaultValue: true)
    {
        HelpKey = "Setting_ShowSavedSearchCounts_Help",
        Order = 115,
    };

    private const string EmptyKey = "none";

    private readonly ISender sender;
    private readonly SavedSearchManager manager;
    private readonly Localizer localizer;
    private readonly ISettingsStore? settings;
    private readonly LibraryItemsSource? source;
    private readonly BrowserPages? pages;
    private readonly ThumbnailLoader? thumbnails;
    private readonly Func<SearchDefinition>? currentSearch;
    private readonly ILogger logger;
    private readonly TimeProvider clock;
    private readonly ILibrarySession? session;
    private readonly Dictionary<Id<SavedSearch>, Tracked> known = [];
    private readonly SemaphoreSlim listing = new(1, 1);
    private UiTimer? recountTimer;
    private CancellationTokenSource? counting;
    private bool counted;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SavedSearchNavigation"/> class.
    /// </summary>
    /// <param name="sender">Sends the list and count queries.</param>
    /// <param name="manager">Opens, renames, updates and deletes saved searches.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="settings">Holds <see cref="ShowCounts"/>, or <see langword="null"/> to always count.</param>
    /// <param name="source">The media browser's items, whose scope opening an entry sets to the whole library, or <see langword="null"/>.</param>
    /// <param name="pages">Swaps pages such as Duplicates with the media browser, or <see langword="null"/>.</param>
    /// <param name="thumbnails">Loads the item of a "find similar" search for its tooltip, or <see langword="null"/> for none.</param>
    /// <param name="currentSearch">Captures the current search, for Update with current search, or <see langword="null"/> without it.</param>
    /// <param name="panel">Provides the navigation panel, to mark a saved or opened search's entry, or <see langword="null"/>.</param>
    /// <param name="session">Holds the open library; opening another one counts its searches at once.</param>
    /// <param name="clock">Times the recount, or <see langword="null"/> for the system clock.</param>
    /// <param name="logger">Logs a search that couldn't be counted.</param>
    public SavedSearchNavigation(
        ISender sender,
        SavedSearchManager manager,
        Localizer localizer,
        ISettingsStore? settings = null,
        LibraryItemsSource? source = null,
        BrowserPages? pages = null,
        ThumbnailLoader? thumbnails = null,
        Func<SearchDefinition>? currentSearch = null,
        Func<NavigationPanelViewModel>? panel = null,
        ILibrarySession? session = null,
        TimeProvider? clock = null,
        ILogger<SavedSearchNavigation>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(localizer);

        this.sender = sender;
        this.manager = manager;
        this.localizer = localizer;
        this.settings = settings;
        this.source = source;
        this.pages = pages;
        this.thumbnails = thumbnails;
        this.currentSearch = currentSearch;
        this.clock = clock ?? TimeProvider.System;
        this.session = session;
        this.logger = logger ?? NullLogger<SavedSearchNavigation>.Instance;
        Section = new NavigationSection(SectionKey, localizer.Get("Navigation_SavedSearches"), order: 60);
        if (panel is not null)
        {
            manager.SelectEntry = async id =>
            {
                if (disposed)
                {
                    return;
                }

                await RefreshListAsync(CancellationToken.None);
                panel().HighlightEntry(SectionKey, id.ToString());
            };
        }

        manager.Changed += OnManagerChangedEvent;
        manager.Updated += OnManagerUpdatedEvent;
        if (settings is not null)
        {
            settings.Changed += OnSettingChangedEvent;
        }

        if (session is not null)
        {
            session.CurrentChanged += OnSessionChangedEvent;
        }
    }

    /// <inheritdoc />
    public NavigationSection Section { get; }

    /// <summary>
    /// Gets the count run under way, or a completed task; for tests and the real-app check.
    /// </summary>
    public Task Counting { get; private set; } = Task.CompletedTask;

    private bool CountsShown => settings?.Get(ShowCounts) ?? true;

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await RefreshListAsync(cancellationToken);
        ScheduleRecount();
    }

    /// <summary>
    /// Counts the saved text searches now, cancelling a run under way; does nothing while counts are off.
    /// </summary>
    public void RecountNow()
    {
        recountTimer?.Stop();
        if (CountsShown)
        {
            StartRecount();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The container disposes it as itself and as a navigation contributor.
        if (disposed)
        {
            return;
        }

        disposed = true;
        manager.Changed -= OnManagerChangedEvent;
        manager.Updated -= OnManagerUpdatedEvent;
        manager.SelectEntry = null;
        if (settings is not null)
        {
            settings.Changed -= OnSettingChangedEvent;
        }

        if (session is not null)
        {
            session.CurrentChanged -= OnSessionChangedEvent;
        }

        recountTimer?.Dispose();
        counting?.Cancel();
        counting?.Dispose();
        counting = null;
        listing.Dispose();
        foreach (var tracked in known.Values)
        {
            tracked.Entry.SetToolTipImage(null, null);
        }
    }

    private void OnManagerChangedEvent(object? sender, EventArgs e) => Post(OnManagerChanged);

    private void OnManagerUpdatedEvent(object? sender, Id<SavedSearch> id) => Post(() => OnSearchUpdated(id));

    private void OnSettingChangedEvent(object? sender, SettingChangedEventArgs e)
    {
        if (e.Setting == ShowCounts)
        {
            Post(OnShowCountsChanged);
        }
    }

    private void OnSessionChangedEvent(object? sender, EventArgs e) => Post(OnLibraryChanged);

    // Its search was replaced: the count of the old one no longer holds, so show the placeholder and count again at once.
    private void OnSearchUpdated(Id<SavedSearch> id)
    {
        if (disposed || !known.TryGetValue(id, out var tracked))
        {
            return;
        }

        tracked.Count = null;
        tracked.Failed = false;
        Show(tracked);
        RecountNow();
    }

    private static void Post(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    private static string IconOf(SavedSearchKind kind) => kind == SavedSearchKind.Image ? "Icon.Image" : "Icon.Search";

    private static void Reconcile(ObservableCollection<NavigationEntry> shown, List<NavigationEntry> desired)
    {
        for (var index = shown.Count - 1; index >= 0; index--)
        {
            if (!desired.Contains(shown[index]))
            {
                shown.RemoveAt(index);
            }
        }

        for (var index = 0; index < desired.Count; index++)
        {
            var at = shown.IndexOf(desired[index]);
            if (at < 0)
            {
                shown.Insert(index, desired[index]);
            }
            else if (at != index)
            {
                shown.Move(at, index);
            }
        }
    }

    // One listing at a time, so an older one never puts back an entry that a newer one removed.
    private async Task RefreshListAsync(CancellationToken cancellationToken)
    {
        await listing.WaitAsync(cancellationToken);
        try
        {
            var summaries = await sender.Send(new GetSavedSearchesQuery(), cancellationToken);
            List<NavigationEntry> desired;
            if (summaries.Count == 0)
            {
                Forget(known.Keys.ToList());
                desired = [Section.Entries.FirstOrDefault(entry => entry.Key == EmptyKey)
                    ?? new NavigationEntry(EmptyKey, localizer.Get("SavedSearch_Empty"), string.Empty, scope: null) { IsMuted = true }];
            }
            else
            {
                var seen = summaries.Select(summary => summary.Id).ToHashSet();
                Forget(known.Keys.Where(id => !seen.Contains(id)).ToList());
                desired = [.. summaries.Select(Track)];
            }

            Reconcile(Section.Entries, desired);
            try
            {
                await ShowItemPicturesAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A picture that can't be shown must not stop the list from counting.
                logger.LogWarning(exception, "Couldn't show the pictures of the saved searches");
            }
        }
        finally
        {
            try
            {
                listing.Release();
            }
            catch (ObjectDisposedException)
            {
                // Disposed while this listing was under way.
            }
        }
    }

    private NavigationEntry Track(SavedSearchSummary summary)
    {
        if (!known.TryGetValue(summary.Id, out var tracked))
        {
            tracked = Create(summary.Id);
            known[summary.Id] = tracked;
        }

        if (tracked.Summary is { } before && before.Kind != summary.Kind)
        {
            // Updated with another kind of search: a count it had no longer holds.
            tracked.Count = null;
            tracked.Failed = false;
        }

        tracked.Summary = summary;
        tracked.Entry.Label = summary.Name;
        tracked.Entry.SetIcon(IconOf(summary.Kind));
        Show(tracked);
        return tracked.Entry;
    }

    private void Forget(List<Id<SavedSearch>> gone)
    {
        foreach (var id in gone)
        {
            known[id].Entry.SetToolTipImage(null, null);
            known.Remove(id);
        }
    }

    private Tracked Create(Id<SavedSearch> id)
    {
        NavigationEntry entry = null!;
        var update = new AsyncRelayCommand(
            () => manager.UpdateAsync(currentSearch!()),
            () => currentSearch is not null && manager.Opened?.Id == id);
        entry = new NavigationEntry(id.ToString(), string.Empty, "Icon.Search", scope: null)
        {
            Open = () => Open(id),
            Actions =
            [
                new NavigationAction(localizer.Get("SavedSearch_Open"), new RelayCommand(() => Open(id))),
                new NavigationAction(localizer.Get("SavedSearch_Rename"), new AsyncRelayCommand(() => manager.RenameAsync(id, entry.Label)), Key.F2),
                new NavigationAction(localizer.Get("SavedSearch_UpdateWithCurrent"), update),
                new NavigationAction(localizer.Get("SavedSearch_Delete"), new AsyncRelayCommand(() => manager.DeleteAsync(id, entry.Label)), Key.Delete),
            ],
        };

        // Picking another entry forgets the opened search, so the star no longer offers to update it.
        entry.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NavigationEntry.IsSelected) && !entry.IsSelected && manager.Opened?.Id == id)
            {
                manager.Forget();
            }
        };
        return new Tracked(entry) { Update = update };
    }

    // The search runs over the whole library in the media browser (DNEW-3, DNEW-5).
    private void Open(Id<SavedSearch> id)
    {
        pages?.ShowBrowser();
        if (source is not null)
        {
            source.Scope = BrowseScope.All;
        }

        _ = manager.OpenAsync(id);
    }

    private void OnManagerChanged()
    {
        if (disposed)
        {
            return;
        }

        foreach (var tracked in known.Values)
        {
            tracked.Update?.NotifyCanExecuteChanged();
        }

        _ = RefreshSafelyAsync();
    }

    private async Task RefreshSafelyAsync()
    {
        try
        {
            await RefreshListAsync(CancellationToken.None);

            // Opening, clearing or renaming a saved search, or deleting one, changes no count: only a search that has no
            // count yet (a new one, or one whose count failed) needs counting.
            if (!disposed && (!counted || NeedsCount()))
            {
                ScheduleRecount();
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // E.g. the library closed meanwhile; the next change refreshes again.
            logger.LogWarning(exception, "Couldn't list the saved searches");
        }
    }

    private bool NeedsCount() =>
        known.Values.Any(tracked => tracked.Summary?.Kind == SavedSearchKind.Text && tracked.Count is null);

    private void OnLibraryChanged()
    {
        if (disposed)
        {
            return;
        }

        recountTimer?.Stop();
        counting?.Cancel();
        counted = false;
    }

    private void OnShowCountsChanged()
    {
        if (disposed)
        {
            return;
        }

        recountTimer?.Stop();
        counting?.Cancel();
        foreach (var tracked in known.Values)
        {
            tracked.Count = null;
            tracked.Failed = false;
            Show(tracked);
        }

        if (CountsShown)
        {
            StartRecount();
        }
    }

    private void ScheduleRecount()
    {
        if (!CountsShown)
        {
            return;
        }

        if (!counted)
        {
            // A library that just opened is counted at once.
            StartRecount();
            return;
        }

        if (recountTimer is null)
        {
            recountTimer = new UiTimer(clock, RecountDelay);
            recountTimer.Tick += (_, _) =>
            {
                recountTimer.Stop();
                StartRecount();
            };
        }

        // Each change starts the wait again: the counts run once the changes stop.
        recountTimer.Stop();
        recountTimer.Start();
    }

    private void StartRecount()
    {
        if (disposed)
        {
            return;
        }

        counted = true;

        // The run it replaces may still be in a query with its token, so it disposes its source itself when it ends.
        counting?.Cancel();
        var run = new CancellationTokenSource();
        counting = run;
        var targets = known.Values.Where(tracked => tracked.Summary?.Kind == SavedSearchKind.Text).ToList();
        foreach (var tracked in targets.Where(tracked => tracked.Count is null))
        {
            tracked.Failed = false;
            Show(tracked);
        }

        Counting = CountAsync(targets, run);
    }

    private async Task CountAsync(List<Tracked> targets, CancellationTokenSource run)
    {
        try
        {
            await CountEachAsync(targets, run.Token);
        }
        finally
        {
            if (ReferenceEquals(run, counting))
            {
                counting = null;
            }

            run.Dispose();
        }
    }

    private async Task CountEachAsync(List<Tracked> targets, CancellationToken cancellationToken)
    {
        foreach (var tracked in targets)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var id = tracked.Summary!.Id;
            int? count = null;
            var failed = false;
            try
            {
                // The search runs on the thread pool; only the result comes back to this thread.
                count = await Task.Run(() => sender.Send(new CountSavedSearchQuery(id), cancellationToken), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Also a cancellation the run didn't ask for (a timeout inside the query): that search failed, the rest go on.
                logger.LogWarning(exception, "Couldn't count the saved search {Id}", id);
                failed = true;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (!known.TryGetValue(id, out var current) || !ReferenceEquals(current, tracked))
            {
                // Deleted meanwhile: the next listing drops it.
                continue;
            }

            if (count is null && !failed)
            {
                if (tracked.Summary?.Kind != SavedSearchKind.Text)
                {
                    // No longer a text search: no count, as the next listing shows it.
                    tracked.Count = null;
                    Show(tracked);
                    continue;
                }

                // A text search that gave no number (the library closed under it): the count failed, not "counting" for ever.
                failed = true;
            }

            tracked.Count = count;
            tracked.Failed = failed;
            Show(tracked);
        }
    }

    // The count, the tooltip and the name screen readers announce, from what is known of the search.
    private void Show(Tracked tracked)
    {
        var entry = tracked.Entry;
        var name = tracked.Summary?.Name ?? entry.Label;
        var kind = tracked.Summary?.Kind ?? SavedSearchKind.Text;
        var counts = CountsShown && kind == SavedSearchKind.Text;
        entry.Count = counts ? tracked.Count : null;
        entry.CountPlaceholder = !counts || tracked.Count is not null
            ? null
            : localizer.Get(tracked.Failed ? "SavedSearch_CountFailedMark" : "SavedSearch_CountPending");
        entry.ToolTipText = kind switch
        {
            SavedSearchKind.Similar when tracked.Summary?.Detail is { } item => $"{name} · {localizer.Format("SavedSearch_DefaultSimilar", item)}",
            SavedSearchKind.Image when tracked.Summary?.Detail is { } file => $"{name} · {file}",
            _ when counts && tracked.Failed => localizer.Format("SavedSearch_ToolTipFailed", name),
            _ => null,
        };
        entry.AccessibleName = !counts
            ? localizer.Format("SavedSearch_EntryName", name)
            : tracked.Count is { } count
                ? localizer.Format(count == 1 ? "SavedSearch_EntryName_One" : "SavedSearch_EntryName_Other", name, Format.Number(count))
                : localizer.Format(tracked.Failed ? "SavedSearch_EntryNameFailed" : "SavedSearch_EntryNameCounting", name);
    }

    // A "find similar" entry shows its first item in the tooltip (design E09-S09 §1).
    private async Task ShowItemPicturesAsync(CancellationToken cancellationToken)
    {
        foreach (var tracked in known.Values.ToList())
        {
            var summary = tracked.Summary;
            var key = summary is { Kind: SavedSearchKind.Similar, ItemId: { } itemId, ItemModifiedAt: { } modified } && thumbnails is not null
                ? FormattableString.Invariant($"{itemId}:{modified.UtcTicks}")
                : null;
            if (key != tracked.FailedPictureKey)
            {
                tracked.FailedPictureKey = null;
            }

            if (key == tracked.Entry.ToolTipImageKey || (key is not null && key == tracked.FailedPictureKey))
            {
                continue;
            }

            ThumbnailLease? lease = null;
            if (key is not null)
            {
                try
                {
                    lease = await thumbnails!.LoadAsync(summary!.ItemId!.Value, summary.ItemModifiedAt!.Value, ThumbnailSize.Small, cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Remembered, so the next refresh doesn't try and log again until the item or its file changes.
                    tracked.FailedPictureKey = key;
                    logger.LogWarning(exception, "Couldn't load the picture of a saved search");
                }
            }

            tracked.Entry.SetToolTipImage(lease is null ? null : key, lease);
        }
    }

    private sealed class Tracked(NavigationEntry entry)
    {
        public NavigationEntry Entry { get; } = entry;

        public SavedSearchSummary? Summary { get; set; }

        public int? Count { get; set; }

        public bool Failed { get; set; }

        public string? FailedPictureKey { get; set; }

        public AsyncRelayCommand? Update { get; init; }
    }
}
