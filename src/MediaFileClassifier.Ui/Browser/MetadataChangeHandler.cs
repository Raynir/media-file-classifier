using Avalonia.Threading;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.CustomFields;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Search.SearchResults;
using MediatR;

namespace MediaFileClassifier.Ui.Browser;

/// <summary>
/// Updates the open views when user values change (D370): the grid reloads at once; for favorites (E11-S01-T01) the
/// Favorite command reads the selection's state again, and for fields and tags (E07-S01-T03) the details panel reloads
/// the item it shows, if it changed. The navigation panel's counts mostly follow the library's own change event; a field
/// or tag change refreshes them too, since resolving suggestions changes the New suggestions count (E08-S06-T04).
/// </summary>
/// <param name="grid">The thumbnail grid.</param>
/// <param name="commands">The Favorite command.</param>
/// <param name="details">The details panel, resolved when a change arrives.</param>
/// <param name="results">The results, listed again when they're sorted by a custom field that changed.</param>
/// <param name="navigation">The navigation panel, resolved when a change arrives, or <see langword="null"/> for none.</param>
/// <param name="review">Single Review, whose editor shows the custom fields too.</param>
public sealed class MetadataChangeHandler(
    Func<ThumbnailGridViewModel> grid,
    FavoriteCommands commands,
    Func<DetailsPanelViewModel> details,
    SearchResultSource results,
    Func<NavigationPanelViewModel>? navigation = null,
    Lazy<ViewModels.Review.SingleReviewViewModel>? review = null)
    : INotificationHandler<ItemsMetadataChanged>, INotificationHandler<CustomFieldsChanged>
{
    /// <inheritdoc />
    public Task Handle(CustomFieldsChanged notification, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.Post(() =>
        {
            details().ReloadCustomFields();
            if (review is { IsValueCreated: true })
            {
                _ = review.Value.Editor.MergeChangesAsync(new HashSet<DescriptiveField>(), tagsChanged: false);
            }
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task Handle(ItemsMetadataChanged notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        // Handlers run on the writing thread; the views are on the UI thread.
        Dispatcher.UIThread.Post(() =>
        {
            if (notification.Change.HasFlag(ItemMetadataChange.Favorite))
            {
                commands.Reload();
            }

            if (notification.Change.HasFlag(ItemMetadataChange.Fields)
                || notification.Change.HasFlag(ItemMetadataChange.Tags)
                || notification.Change.HasFlag(ItemMetadataChange.CustomFields))
            {
                details().Reload(notification.ItemIds, notification.Fields, notification.Change.HasFlag(ItemMetadataChange.Tags));
                navigation?.Invoke().RequestCountsRefresh();
            }

            if (notification.Change.HasFlag(ItemMetadataChange.Analysis))
            {
                details().Strip?.Reload(notification.ItemIds);
            }

            if (notification.Change != ItemMetadataChange.Favorite)
            {
                details().History?.OnChanged(notification.ItemIds);
            }

            var isReordered = notification.Change.HasFlag(ItemMetadataChange.CustomFields) && results.OnCustomValuesChanged(notification.CustomFields);
            _ = grid().RefreshNowAsync(isReordered);
        });

        return Task.CompletedTask;
    }
}
