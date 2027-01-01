using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;

namespace MediaFileClassifier.Ui.ViewModels.Navigation;

/// <summary>
/// The navigation panel (E13-S02) in the shell's Navigation region (D111): the sections that
/// <see cref="INavigationContributor"/>s add, in order. Selecting an entry sets the media browser's scope. Counts are
/// refreshed when a library opens and, at most once a second, while its items change (E13-S02-T04). Collapsed, the
/// panel is the icon rail (D108). Use it on the UI thread.
/// </summary>
public sealed partial class NavigationPanelViewModel : ViewModelBase, IDisposable
{
    /// <summary>
    /// The shortest time between two count refreshes while items change.
    /// </summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IReadOnlyList<INavigationContributor> contributors;
    private readonly LibraryItemsSource source;
    private readonly ILibrarySession session;
    private readonly ShellLayout layout;
    private readonly BrowserPages? pages;
    private bool restoring;
    private IMediaItemRepository? watched;
    private IDuplicateGroupRepository? watchedDuplicates;
    private IAnalyzerStateRepository? watchedAnalysis;
    private readonly TimeProvider clock;
    private UiTimer? refreshTimer;
    private bool refreshPending;
    private NavigationEntry? selected;

    /// <summary>
    /// Initializes a new instance of the <see cref="NavigationPanelViewModel"/> class.
    /// </summary>
    /// <param name="contributors">Add the sections.</param>
    /// <param name="source">The browser's results, whose scope the selection sets.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="layout">The panel's collapsed state and the collapsed sections.</param>
    /// <param name="dialogs">Raises when the folders dialog closes.</param>
    /// <param name="pages">Swaps pages such as Duplicates with the media browser, or <c>null</c> for none.</param>
    /// <param name="clock">Times the refresh, or <c>null</c> for the system clock.</param>
    public NavigationPanelViewModel(
        IEnumerable<INavigationContributor> contributors,
        LibraryItemsSource source,
        ILibrarySession session,
        ShellLayout layout,
        LibraryDialogs dialogs,
        BrowserPages? pages = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        ArgumentNullException.ThrowIfNull(dialogs);

        this.contributors = [.. contributors.OrderBy(contributor => contributor.Section.Order)];
        this.source = source;
        this.session = session;
        this.layout = layout;
        this.clock = clock ?? TimeProvider.System;
        this.pages = pages;
        if (pages is not null)
        {
            pages.RunComparisonClosed += (_, _) => OnRunComparisonClosed();
        }

        Sections = [.. this.contributors.Select(contributor => contributor.Section)];
        foreach (var section in Sections)
        {
            section.IsExpanded = !layout.CollapsedNavigationSections.Contains(section.Key);
            section.PropertyChanged += OnSectionChanged;
        }

        layout.Navigation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SidePanel.IsRail))
            {
                OnPropertyChanged(nameof(IsCollapsed));
            }
        };
        layout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellLayout.CollapsedNavigationSections))
            {
                foreach (var section in Sections)
                {
                    section.IsExpanded = !layout.CollapsedNavigationSections.Contains(section.Key);
                }
            }
        };
        // Picking an entry closes the navigation drawer (E13-S07), so the results show.
        var shownScope = source.Scope;
        source.Changed += (_, _) =>
        {
            if (source.Scope != shownScope)
            {
                shownScope = source.Scope;
                layout.Navigation.IsDrawerOpen = false;
            }
        };
        session.CurrentChanged += (_, _) =>
        {
            // At once, so the browser never queries the new library with a folder of the old one.
            source.Scope = BrowseScope.All;
            Post(OnLibraryChanged);
        };
        dialogs.Closed += (_, _) => RequestRefresh();
    }

    /// <summary>
    /// Gets the sections, in order.
    /// </summary>
    public IReadOnlyList<NavigationSection> Sections { get; }

    /// <summary>
    /// Gets a value indicating whether the panel is collapsed to its icon rail.
    /// </summary>
    public bool IsCollapsed => layout.Navigation.IsRail;

    /// <summary>
    /// Gets or sets the item selected in the tree: an entry, or a section header, which doesn't change the scope.
    /// </summary>
    [ObservableProperty]
    public partial object? SelectedItem { get; set; }

    /// <summary>
    /// Gets the selected entry, whose scope the browser shows.
    /// </summary>
    public NavigationEntry? SelectedEntry => selected;

    /// <summary>
    /// Starts following the open library: selects All media, unless the dashboard shows and stays (D1360), and refreshes
    /// the sections. The shell calls it when a library opens.
    /// </summary>
    /// <returns>A task that completes when the sections are refreshed.</returns>
    public async Task ActivateAsync()
    {
        Watch();
        if (pages?.IsDashboardShown == true)
        {
            HighlightEntry(LibraryNavigation.SectionKey, LibraryNavigation.DashboardKey);
        }
        else
        {
            Select(FirstSelectable());
        }

        await RefreshAsync();

        // Opening a library checks its folders after this runs; refresh once more for their Online/Offline state.
        Post(RequestRefresh);
    }

    /// <summary>
    /// Refreshes every section's entries and counts now.
    /// </summary>
    /// <returns>A task that completes when they're refreshed.</returns>
    public async Task RefreshAsync()
    {
        refreshPending = false;
        foreach (var contributor in contributors)
        {
            await contributor.RefreshAsync(CancellationToken.None);
        }

        // The selected folder may be gone, e.g. removed.
        if (selected is not null && Find(entry => ReferenceEquals(entry, selected)) is null)
        {
            Select(FirstSelectable());
        }
        else if (selected?.Scope is CollectionScope shown && source.Scope is CollectionScope open && open.CollectionId == shown.CollectionId && open != shown)
        {
            // Include sub-collections was switched (E11-S04), or the last sub-collection went: the same collection shows
            // another set of items.
            source.Scope = shown;
        }
    }

    /// <summary>
    /// Selects an entry of a section by its key, e.g. the collection that was just created.
    /// </summary>
    /// <param name="sectionKey">The section's key.</param>
    /// <param name="entryKey">The entry's key within the section.</param>
    /// <returns>The entry that was selected, or <see langword="null"/> when there is none with the key.</returns>
    public NavigationEntry? SelectEntry(string sectionKey, string entryKey)
    {
        var entry = Sections.FirstOrDefault(section => section.Key == sectionKey)?.Entries
            .Select(candidate => candidate.Find(found => found.Key == entryKey))
            .FirstOrDefault(found => found is not null);
        Select(entry);
        return entry;
    }

    /// <summary>
    /// Marks an entry of a section as the selected one without doing what picking it does, e.g. the saved search that was
    /// just saved or opened from the search bar (E09-S09-T03), whose search already shows.
    /// </summary>
    /// <param name="sectionKey">The section's key.</param>
    /// <param name="entryKey">The entry's key within the section.</param>
    /// <returns>The entry, or <see langword="null"/> when there is none with the key.</returns>
    public NavigationEntry? HighlightEntry(string sectionKey, string entryKey)
    {
        var entry = Sections.FirstOrDefault(section => section.Key == sectionKey)?.Entries
            .Select(candidate => candidate.Find(found => found.Key == entryKey))
            .FirstOrDefault(found => found is not null);
        return Highlight(entry);
    }

    /// <summary>
    /// Highlights the entry of a scope the browser shows, without opening it. Nothing changes when the panel
    /// has no entry for it.
    /// </summary>
    /// <param name="scope">The scope.</param>
    public void HighlightScope(BrowseScope scope) => Highlight(Find(entry => entry.Scope is not null && entry.Scope == scope));

    private NavigationEntry? Highlight(NavigationEntry? entry)
    {
        if (entry is not { IsSelectable: true } || ReferenceEquals(entry, selected))
        {
            return entry;
        }

        if (selected is not null)
        {
            selected.IsSelected = false;
        }

        selected = entry;
        entry.IsSelected = true;
        ExpandAncestors(entry);
        restoring = true;
        try
        {
            SelectedItem = entry;
        }
        finally
        {
            restoring = false;
        }

        OnPropertyChanged(nameof(SelectedEntry));
        return entry;
    }

    /// <summary>
    /// Finds the entry of a collection, at any depth of the Collections tree (E11-S04).
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <returns>Its entry, or <see langword="null"/> when it isn't shown.</returns>
    public NavigationEntry? FindCollection(Id<Collection> id) => Find(entry => entry.CollectionId == id);

    /// <summary>
    /// Adds dropped folders through a section that takes them, e.g. Folders (E02-S03).
    /// </summary>
    /// <param name="section">The section they were dropped on, or <c>null</c> for the first one that takes folders.</param>
    /// <param name="folders">The folders.</param>
    /// <returns>A task that completes when they're handled.</returns>
    public Task DropFoldersAsync(NavigationSection? section, IReadOnlyList<FolderHandle> folders)
    {
        var target = section?.DropFolders is not null ? section : Sections.FirstOrDefault(candidate => candidate.DropFolders is not null);
        return target?.DropFolders is { } drop && folders.Count > 0 ? drop(folders) : Task.CompletedTask;
    }

    /// <summary>
    /// Selects an entry, e.g. from the icon rail.
    /// </summary>
    /// <param name="entry">The entry.</param>
    [RelayCommand]
    public void Select(NavigationEntry? entry)
    {
        if (entry is not { IsSelectable: true })
        {
            return;
        }

        // A comparison with choices not applied, or a running bulk action, asks first: the entry is selected once the
        // user leaves, and Stay keeps the current one. The open queue's own entry reloads it instead (E08-S06-T04).
        var reopens = entry.Open is not null && ReferenceEquals(entry, selected);
        if (!reopens && pages is not null && !pages.TryLeave(() => Select(entry)))
        {
            restoring = true;
            try
            {
                SelectedItem = selected;
            }
            finally
            {
                restoring = false;
            }

            return;
        }

        if (selected is not null)
        {
            selected.IsSelected = false;
        }

        selected = entry;
        entry.IsSelected = true;
        ExpandAncestors(entry);
        if (entry.Open is { } open)
        {
            // A page takes the browser's place; the browser keeps its scope for when the user comes back.
            open();
            layout.Navigation.IsDrawerOpen = false;
        }
        else
        {
            pages?.ShowBrowser();
            source.Scope = entry.Scope!;
        }

        if (!ReferenceEquals(SelectedItem, entry))
        {
            SelectedItem = entry;
        }

        OnPropertyChanged(nameof(SelectedEntry));
    }

    // Esc or ✕ closed the New suggestions queue: the entry of the browser's scope is highlighted again, so the queue's
    // entry can be picked once more. A page such as Review that came back keeps its entry.
    private void OnRunComparisonClosed()
    {
        if (selected?.Open is null || pages is null || pages.IsPageWithEntryShown)
        {
            return;
        }

        var scope = source.Scope;
        if ((Find(entry => entry.Scope is not null && entry.Scope == scope) ?? FirstSelectable()) is not { } shown)
        {
            return;
        }

        selected.IsSelected = false;
        selected = shown;
        shown.IsSelected = true;
        SelectedItem = shown;
        OnPropertyChanged(nameof(SelectedEntry));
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

    // A section header or a placeholder leaves the browser's scope as it is, so the keyboard can move across headers.
    partial void OnSelectedItemChanged(object? value)
    {
        if (!restoring && value is NavigationEntry { IsSelectable: true } entry)
        {
            Select(entry);
        }
    }

    // A collection picked from elsewhere, e.g. the Add to collection picker, shows in the tree (D706).
    private void ExpandAncestors(NavigationEntry entry)
    {
        foreach (var root in Sections.SelectMany(section => section.Entries))
        {
            if (Ancestors(root, entry) is { } path)
            {
                foreach (var ancestor in path)
                {
                    ancestor.IsExpanded = true;
                }

                return;
            }
        }
    }

    private static List<NavigationEntry>? Ancestors(NavigationEntry node, NavigationEntry target)
    {
        foreach (var child in node.Children)
        {
            if (ReferenceEquals(child, target))
            {
                return [node];
            }

            if (Ancestors(child, target) is { } path)
            {
                path.Add(node);
                return path;
            }
        }

        return null;
    }

    // The first entry the browser shows, All media: an entry before it that opens a page, the dashboard, isn't the start (D1360).
    private NavigationEntry? FirstSelectable()
    {
        var selectable = Sections.SelectMany(section => section.Entries).Where(entry => entry.IsSelectable).ToList();
        return selectable.Find(entry => entry.Scope is not null) ?? selectable.FirstOrDefault();
    }

    private NavigationEntry? Find(Func<NavigationEntry, bool> match) =>
        Sections.SelectMany(section => section.Entries).Select(entry => entry.Find(match)).FirstOrDefault(found => found is not null);

    private void OnLibraryChanged()
    {
        if (session.Current is not null)
        {
            _ = ActivateAsync();
        }
        else
        {
            Watch();
        }
    }

    private void OnSectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is NavigationSection section && e.PropertyName == nameof(NavigationSection.IsExpanded))
        {
            layout.SetNavigationSectionCollapsed(section.Key, !section.IsExpanded);
        }
    }

    private void Watch()
    {
        var items = session.Current?.Items;
        if (ReferenceEquals(items, watched))
        {
            return;
        }

        if (watched is not null)
        {
            watched.Changed -= OnItemsChanged;
        }

        watched = items;
        if (watched is not null)
        {
            watched.Changed += OnItemsChanged;
        }

        // Reconciling groups changes the Duplicates count.
        if (watchedDuplicates is not null)
        {
            watchedDuplicates.Changed -= OnItemsChanged;
        }

        watchedDuplicates = session.Current?.Duplicates;
        if (watchedDuplicates is not null)
        {
            watchedDuplicates.Changed += OnItemsChanged;
        }

        // A new analysis run puts an item in the review queue, or sends it back (E08-S01-T04).
        if (watchedAnalysis is not null)
        {
            watchedAnalysis.Changed -= OnItemsChanged;
        }

        watchedAnalysis = session.Current?.AnalyzerStates;
        if (watchedAnalysis is not null)
        {
            watchedAnalysis.Changed += OnItemsChanged;
        }
    }

    private void OnItemsChanged(object? sender, EventArgs e) => Post(RequestRefresh);

    /// <summary>
    /// Refreshes the counts within a second, e.g. after user values changed: resolving suggestions changes the New
    /// suggestions count (E08-S06-T04). Call it on the UI thread.
    /// </summary>
    public void RequestCountsRefresh() => RequestRefresh();

    // At most one refresh a second: the first change starts the timer, and the refresh at its tick covers the
    // changes made meanwhile.
    private void RequestRefresh()
    {
        if (refreshPending)
        {
            return;
        }

        refreshPending = true;
        if (refreshTimer is null)
        {
            refreshTimer = new UiTimer(clock, RefreshInterval);
            refreshTimer.Tick += async (_, _) =>
            {
                refreshTimer.Stop();
                refreshPending = false;
                try
                {
                    if (session.Current is not null)
                    {
                        await RefreshAsync();
                    }
                }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    // E.g. the library closed during the refresh; the next change refreshes again.
                }
            };
        }

        refreshTimer.Start();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        refreshTimer?.Dispose();
    }
}
