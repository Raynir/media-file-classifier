using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Monitoring;
using MediatR;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Tells the synchronizer about changed, paired and moved items and about folders whose drive is back (E07-S10-T03).
/// </summary>
/// <param name="synchronizer">Writes the sidecars.</param>
public sealed class SidecarChangeHandler(SidecarSynchronizer synchronizer) :
    INotificationHandler<ItemsMetadataChanged>,
    INotificationHandler<SidecarsNeeded>,
    INotificationHandler<FoldersReconnected>
{
    // What a sidecar can hold; favorites and custom fields have no place in it.
    private const ItemMetadataChange Written = ItemMetadataChange.Fields | ItemMetadataChange.Tags | ItemMetadataChange.Analysis;

    /// <inheritdoc />
    public Task Handle(ItemsMetadataChanged notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if ((notification.Change & Written) != 0)
        {
            synchronizer.Request(notification.ItemIds.Distinct().ToDictionary(id => id, _ => SidecarNeed.Update));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task Handle(SidecarsNeeded notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        synchronizer.Request(notification.ItemIds.Distinct().ToDictionary(
            id => id,
            id => notification.Foreign.TryGetValue(id, out var keys) ? SidecarNeed.Check with { Keys = keys } : SidecarNeed.Check));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task Handle(FoldersReconnected notification, CancellationToken cancellationToken)
    {
        synchronizer.Request();
        return Task.CompletedTask;
    }
}
