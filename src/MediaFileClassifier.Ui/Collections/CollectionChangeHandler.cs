using Avalonia.Threading;
using MediaFileClassifier.Ui.Search.Filters;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.LibraryItems;
using MediaFileClassifier.UseCases.Collections;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Brings the navigation panel and the open results up to date when collections or their memberships change, wherever the
/// change came from: the panel's counts, and the browser when it shows a collection (E11-S02).
/// </summary>
/// <param name="navigation">The navigation panel.</param>
/// <param name="source">The browser's results, whose scope tells whether a collection is open.</param>
/// <param name="grid">The results grid.</param>
/// <param name="details">The details panel's Collections section.</param>
/// <param name="filters">The filter bar, whose list of collections changes.</param>
/// <param name="header">The header of the open collection, whose name and counts change.</param>
/// <param name="results">The browser's results, which list the open collection's items again.</param>
public sealed class CollectionChangeHandler(Func<NavigationPanelViewModel> navigation, LibraryItemsSource source, Func<ThumbnailGridViewModel> grid, Func<DetailsCollectionsViewModel> details, Func<FilterBarViewModel> filters, Func<CollectionHeaderViewModel> header, SearchResultSource results)
    : INotificationHandler<CollectionsChanged>
{
    /// <inheritdoc />
    public Task Handle(CollectionsChanged notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // Handlers run on the writing thread; the views are on the UI thread.
        Dispatcher.UIThread.Post(() =>
        {
            navigation().RequestCountsRefresh();
            details().RequestRefresh();
            filters().ReloadEntityOptions();
            header().RequestRefresh();
            if (source.Scope is CollectionScope && notification.Change.HasFlag(CollectionChange.Memberships))
            {
                // A new search, so the listed order and ids are read afresh (a reorder changes only those).
                results.Refresh();
                _ = grid().RefreshNowAsync();
            }
        });
        return Task.CompletedTask;
    }
}
