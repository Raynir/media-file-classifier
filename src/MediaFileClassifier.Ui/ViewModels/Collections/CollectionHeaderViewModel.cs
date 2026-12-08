using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Collections;

/// <summary>
/// The header above the results while a collection is open (E11-S03-T01, D701): its name, how many items match and how many
/// of the collection are missing, a menu, and, while a search or a filter is on, the scope chip "In: Wedding" with a link to
/// search the whole library instead. It also gives the search box its "Search in Wedding" placeholder. It follows the browse
/// scope and is empty for any other. A collection that disappears while it is open sends the browser back to All media.
/// </summary>
public sealed partial class CollectionHeaderViewModel : ViewModelBase
{
    private readonly LibraryItemsSource browse;
    private readonly SearchResultSource search;
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly CollectionManager manager;
    private readonly Func<NavigationPanelViewModel> navigation;
    private readonly INotificationService notifications;
    private readonly ILogger logger;
    private readonly CollectionCovers? covers;
    private NavigationEntry? coverEntry;
    private Id<Collection>? collectionId;
    private int shownCount;
    private int missing;
    private int ownCount;
    private int subCount;
    private bool applying;
    private int saving;
    private int saveStamp;
    private int version;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionHeaderViewModel"/> class.
    /// </summary>
    /// <param name="browse">The browse scope.</param>
    /// <param name="search">The results, whose search and filters decide the scope chip.</param>
    /// <param name="sender">Reads the collection.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="manager">Renames and deletes the collection.</param>
    /// <param name="navigation">The navigation panel, to go back to All media.</param>
    /// <param name="notifications">Shows the toast of a collection that went.</param>
    /// <param name="logger">Logs a refresh that failed.</param>
    /// <param name="covers">Chooses the collection's cover, or <see langword="null"/> for a header without cover commands.</param>
    public CollectionHeaderViewModel(
        LibraryItemsSource browse,
        SearchResultSource search,
        ISender sender,
        Localizer localizer,
        CollectionManager manager,
        Func<NavigationPanelViewModel> navigation,
        INotificationService notifications,
        ILogger<CollectionHeaderViewModel>? logger = null,
        CollectionCovers? covers = null)
    {
        this.browse = browse;
        this.search = search;
        this.sender = sender;
        this.localizer = localizer;
        this.manager = manager;
        this.navigation = navigation;
        this.notifications = notifications;
        this.logger = logger ?? NullLogger<CollectionHeaderViewModel>.Instance;
        this.covers = covers;
        if (covers is not null)
        {
            covers.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CollectionCovers.IsPicking))
                {
                    Post(() => OnPropertyChanged(nameof(IsPicking)));
                }
            };
        }

        PlaceholderText = localizer.Get("Search_Placeholder");
        browse.Changed += (_, _) => Post(RequestRefresh);
        search.Changed += (_, _) => Post(RequestRefresh);
    }

    /// <summary>
    /// Gets a value indicating whether a collection is open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsVisible { get; private set; }

    /// <summary>
    /// Gets the open collection's name.
    /// </summary>
    [ObservableProperty]
    public partial string Name { get; private set; } = string.Empty;

    /// <summary>
    /// Gets "214 items" with "· 3 missing" when the collection has missing items.
    /// </summary>
    [ObservableProperty]
    public partial string Subtitle { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the open collection has sub-collections, so the Include sub-collections check box
    /// shows (E11-S04, D708).
    /// </summary>
    [ObservableProperty]
    public partial bool IsParent { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the open collection shows its sub-collections' items too. Setting it from
    /// the check box saves it with the collection.
    /// </summary>
    [ObservableProperty]
    public partial bool IncludeSubCollections { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether the open collection has no items at all, whatever the search and filters.
    /// </summary>
    [ObservableProperty]
    public partial bool IsEmptyCollection { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the scope chip and the link to the whole library show: a search or a filter is on.
    /// </summary>
    [ObservableProperty]
    public partial bool IsScopeChipVisible { get; private set; }

    /// <summary>
    /// Gets the scope chip's text, "In: Wedding".
    /// </summary>
    [ObservableProperty]
    public partial string ChipText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the search box's placeholder: "Search in Wedding" while a collection is open, "Search" otherwise.
    /// </summary>
    [ObservableProperty]
    public partial string PlaceholderText { get; private set; }

    /// <summary>
    /// Gets the collection's cover picture, the one its navigation entry shows, or <see langword="null"/> for none: the
    /// header then shows the collection icon (E11-S03-T03).
    /// </summary>
    [ObservableProperty]
    public partial Bitmap? CoverImage { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the cover commands exist, so the menu offers them.
    /// </summary>
    public bool HasCoverCommands => covers is not null;

    /// <summary>
    /// Gets a value indicating whether the user is picking an item for the cover, so the hint strip shows.
    /// </summary>
    public bool IsPicking => covers?.IsPicking == true;

    /// <summary>
    /// Gets the open collection, or <see langword="null"/>.
    /// </summary>
    public Id<Collection>? CollectionId => collectionId;

    /// <summary>
    /// Tells the header how many items the results hold, which the grid counts.
    /// </summary>
    /// <param name="count">The number of items matching the search and the filters.</param>
    public void SetShownCount(int count)
    {
        shownCount = count;
        UpdateSubtitle();
    }

    /// <summary>
    /// Asks for a refresh without waiting, e.g. when collections or their members changed.
    /// </summary>
    public void RequestRefresh() => _ = RefreshAsync();

    /// <summary>
    /// Reads the open collection again and updates the texts.
    /// </summary>
    /// <returns>A task that completes when the header is current.</returns>
    public async Task RefreshAsync()
    {
        var current = ++version;

        // A read that overlapped a save may predate it: only one that saw no save start or end is applied (MFC-1118).
        var stamp = saving == 0 ? saveStamp : -1;
        if (browse.Scope is not CollectionScope scope)
        {
            Clear();
            return;
        }

        try
        {
            var roots = await sender.Send(new GetCollectionTreeQuery());
            var node = Find(roots, scope.CollectionId);
            var summary = node?.Collection;
            if (current != version)
            {
                return;
            }

            if (node is null || summary is null)
            {
                Clear();
                navigation().SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);
                notifications.Notify(new Notification(localizer["CollectionHeader_Gone"], NotificationSeverity.Info));
                return;
            }

            var lost = await sender.Send(new CountLibraryItemsQuery(new MediaItemFilter { CollectionId = scope.CollectionId, IncludeSubCollections = scope.IncludeSubCollections, Status = MediaItemStatus.Missing }));
            if (current != version)
            {
                return;
            }

            collectionId = scope.CollectionId;
            WatchCover();
            missing = lost;
            Name = summary.Name;
            IsEmptyCollection = summary.ItemCount == 0;
            ownCount = summary.ItemCount;
            subCount = node.SubCollectionItemCount;
            IsParent = node.Children.Count > 0;
            if (saving == 0 && saveStamp == stamp)
            {
                // While a toggle is being saved, this read may predate it and would put the check box back (MFC-1118).
                applying = true;
                IncludeSubCollections = summary.IncludeSubCollections;
                applying = false;
            }

            IsVisible = true;
            UpdateChip();
            UpdateSubtitle();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // E.g. the library closed meanwhile; the next change shows the right thing.
            logger.LogWarning(ex, "Couldn't show the collection header");
        }
    }

    /// <summary>
    /// Saves the Include sub-collections setting of the open collection, which gives the open view its new scope.
    /// </summary>
    /// <param name="include">Whether the collection shows its sub-collections' items too.</param>
    /// <returns>A task that completes when it is saved.</returns>
    public async Task ApplyIncludeSubCollectionsAsync(bool include)
    {
        if (collectionId is not { } id)
        {
            return;
        }

        saving++;
        saveStamp++;
        try
        {
            await manager.SetIncludeSubCollectionsAsync(id, include);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning(ex, "Couldn't save Include sub-collections");
            Post(RequestRefresh);
        }
        finally
        {
            saving--;
            saveStamp++;
        }
    }

    partial void OnIncludeSubCollectionsChanged(bool value)
    {
        if (!applying)
        {
            _ = ApplyIncludeSubCollectionsAsync(value);
        }

        UpdateSubtitle();
    }

    [RelayCommand]
    private Task RenameAsync() => collectionId is { } id ? manager.RenameAsync(id, Name) : Task.CompletedTask;

    [RelayCommand]
    private Task DeleteAsync() => collectionId is { } id ? manager.DeleteAsync(id, Name) : Task.CompletedTask;

    [RelayCommand]
    private void UseItemAsCover()
    {
        if (collectionId is { } id)
        {
            covers?.StartPick(id);
        }
    }

    [RelayCommand]
    private Task ChooseCoverImageAsync() => collectionId is { } id && covers is not null ? covers.ChooseImageAsync(id) : Task.CompletedTask;

    [RelayCommand]
    private Task ResetCoverAsync() => collectionId is { } id && covers is not null ? covers.ResetAsync(id) : Task.CompletedTask;

    [RelayCommand]
    private void CancelPick() => covers?.CancelPick();

    /// <summary>
    /// Makes a dropped image file the collection's cover.
    /// </summary>
    /// <param name="path">The image file.</param>
    /// <returns>A task that completes when the cover is set or has failed.</returns>
    public Task DropCoverImageAsync(string path) =>
        collectionId is { } id && covers is not null ? covers.UseImageAsync(id, path) : Task.CompletedTask;

    // The header shows the picture its navigation entry has, which the panel keeps up to date with the cover.
    private void WatchCover()
    {
        var entry = navigation().SelectedEntry is { Scope: CollectionScope scope } selected && scope.CollectionId == collectionId ? selected : null;
        if (!ReferenceEquals(entry, coverEntry))
        {
            if (coverEntry is not null)
            {
                coverEntry.PropertyChanged -= OnCoverEntryChanged;
            }

            coverEntry = entry;
            if (coverEntry is not null)
            {
                coverEntry.PropertyChanged += OnCoverEntryChanged;
            }
        }

        CoverImage = coverEntry?.CoverImage;
    }

    private void OnCoverEntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NavigationEntry.CoverImage))
        {
            Post(() => CoverImage = coverEntry?.CoverImage);
        }
    }

    // Goes to All media, which keeps the search text and the filters, so the same search runs everywhere.
    [RelayCommand]
    private void SearchWholeLibrary() => navigation().SelectEntry(LibraryNavigation.SectionKey, LibraryNavigation.AllMediaKey);

    private void Clear()
    {
        collectionId = null;
        WatchCover();
        missing = 0;
        ownCount = 0;
        subCount = 0;
        IsParent = false;
        IsVisible = false;
        IsEmptyCollection = false;
        Name = string.Empty;
        IsScopeChipVisible = false;
        ChipText = string.Empty;
        Subtitle = string.Empty;
        PlaceholderText = localizer.Get("Search_Placeholder");
    }

    private void UpdateChip()
    {
        IsScopeChipVisible = IsVisible && (search.IsSearchContext || !search.Filters.IsEmpty);
        ChipText = localizer.Format("CollectionHeader_Chip", Name);
        PlaceholderText = localizer.Format("Search_PlaceholderIn", Name);
    }

    private void UpdateSubtitle()
    {
        // The split shows only while the grid holds exactly what the collection and its sub-collections hold, so a search or a
        // filter, which narrows the grid, never makes the numbers contradict each other (D708).
        var split = IsParent && IncludeSubCollections && subCount > 0 && shownCount > 1 && shownCount == ownCount + subCount;
        var items = shownCount == 1
            ? localizer["CollectionHeader_OneItem"]
            : split
                ? localizer.Format("CollectionHeader_ItemsWithSubs", Format.Number(shownCount), Format.Number(ownCount), Format.Number(subCount))
                : localizer.Format("CollectionHeader_Items", Format.Number(shownCount));
        Subtitle = missing > 0 ? items + " " + localizer.Format("CollectionHeader_Missing", Format.Number(missing)) : items;
    }

    private static CollectionTreeNode? Find(IEnumerable<CollectionTreeNode> nodes, Id<Collection> id)
    {
        foreach (var node in nodes)
        {
            if (node.Collection.Id == id)
            {
                return node;
            }

            if (Find(node.Children, id) is { } found)
            {
                return found;
            }
        }

        return null;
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
}
