using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Browsing;
using MediaFileClassifier.UseCases.Browsing.Selection;
using MediaFileClassifier.UseCases.Collections.AddToCollection;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediaFileClassifier.UseCases.Collections.RemoveFromCollection;
using MediaFileClassifier.UseCases.Collections.ReorderCollectionItems;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Adds items to collections and removes them (E11-S02-T03, D695, D697, D698): from the Add to collection submenu, the
/// picker, a drop on the navigation panel and Remove from collection. Every change tells the user in a toast with Undo,
/// which puts back exactly what the change did. Use it on the UI thread.
/// </summary>
/// <param name="sender">Sends the collection use cases.</param>
/// <param name="selection">The media browser's selection.</param>
/// <param name="notifications">Shows the result.</param>
/// <param name="dialogs">Shows the picker.</param>
/// <param name="manager">Creates a collection from "New collection…".</param>
/// <param name="localizer">UI strings.</param>
/// <param name="navigation">The navigation panel, whose open collection "Remove from" acts on.</param>
/// <param name="logger">Logs an undo that failed.</param>
public sealed class CollectionMembership(
    ISender sender,
    SelectionModel selection,
    INotificationService notifications,
    ICollectionDialogs dialogs,
    CollectionManager manager,
    Localizer localizer,
    Func<NavigationPanelViewModel> navigation,
    ILogger<CollectionMembership>? logger = null)
{
    /// <summary>
    /// The command ID the Undo button of a toast runs.
    /// </summary>
    public const string UndoCommandId = "collection.undo-last";

    /// <summary>
    /// How many collections the Add to collection submenu lists before "More collections…" (D695).
    /// </summary>
    public const int RecentCount = 8;

    private const string ToastKey = "collections.membership";

    private Func<Task>? undo;

    /// <summary>
    /// Gets a value indicating whether a change can be undone.
    /// </summary>
    public bool CanUndo => undo is not null;

    /// <summary>
    /// Gets the collection that is open in the browser, or <see langword="null"/> when the scope is not a collection.
    /// </summary>
    /// <returns>Its ID and name.</returns>
    public (Id<Collection> Id, string Name)? OpenCollection() =>
        navigation().SelectedEntry is { Scope: CollectionScope scope } entry ? (scope.CollectionId, entry.Label) : null;

    /// <summary>
    /// Gets the items the selection stands for.
    /// </summary>
    /// <returns>The IDs; empty when nothing is selected.</returns>
    public Task<IReadOnlyList<Id<MediaItem>>> SelectedIdsAsync() => sender.Send(new ResolveItemSelectionQuery(selection.Snapshot()));

    /// <summary>
    /// Lists the entries of the Add to collection submenu for items.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The recent collections with how many of the items each holds, and the total number of collections.</returns>
    public async Task<(IReadOnlyList<CollectionChoice> Recent, int Total)> RecentChoicesAsync(IReadOnlyList<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        var all = await sender.Send(new GetCollectionsQuery(CollectionOrder.Recent), cancellationToken);
        var held = await HeldAsync(itemIds, cancellationToken);
        return ([.. all.Take(RecentCount).Select(collection => new CollectionChoice(collection, held.GetValueOrDefault(collection.Id), itemIds.Count))], all.Count);
    }

    /// <summary>
    /// Adds items to a collection and tells the user, with Undo.
    /// </summary>
    /// <param name="collectionId">The collection.</param>
    /// <param name="name">Its name.</param>
    /// <param name="itemIds">The items.</param>
    /// <returns>A task that completes when the items are added.</returns>
    public async Task AddAsync(Id<Collection> collectionId, string name, IReadOnlyList<Id<MediaItem>> itemIds)
    {
        if (itemIds.Count == 0)
        {
            return;
        }

        var added = await sender.Send(new AddToCollectionCommand(collectionId, itemIds));
        var already = itemIds.Count - added.Count;
        var text = added.Count == 0
            ? localizer.Format("CollectionsToast_AlreadyIn", name)
            : already == 0
                ? localizer.Format("CollectionsToast_Added", Format.Number(added.Count), name)
                : localizer.Format("CollectionsToast_AddedSome", Format.Number(added.Count), name, Format.Number(already));
        Tell(text, added.Count == 0 ? null : async () => await sender.Send(new RemoveFromCollectionCommand(collectionId, added)));
    }

    /// <summary>
    /// Removes items from a collection and tells the user, with Undo.
    /// </summary>
    /// <param name="collectionId">The collection.</param>
    /// <param name="name">Its name.</param>
    /// <param name="itemIds">The items.</param>
    /// <returns>How many items were removed.</returns>
    public async Task<int> RemoveAsync(Id<Collection> collectionId, string name, IReadOnlyList<Id<MediaItem>> itemIds)
    {
        if (itemIds.Count == 0)
        {
            return 0;
        }

        var removed = await sender.Send(new RemoveFromCollectionCommand(collectionId, itemIds));
        if (removed.Count > 0)
        {
            Tell(
                localizer.Format("CollectionsToast_Removed", Format.Number(removed.Count), name),
                async () => await sender.Send(new AddToCollectionCommand(collectionId, removed)));
        }

        return removed.Count;
    }

    /// <summary>
    /// Removes the selected items from the open collection. A parent that shows its sub-collections' items holds none of
    /// them itself, so when nothing was removed a toast says to open the sub-collection instead of doing nothing silently.
    /// </summary>
    /// <returns>A task that completes when they are removed.</returns>
    public async Task RemoveSelectedFromOpenAsync()
    {
        if (OpenCollection() is not { } open)
        {
            return;
        }

        var ids = await SelectedIdsAsync();
        var removed = await RemoveAsync(open.Id, open.Name, ids);
        if (removed == 0 && ids.Count > 0 && navigation().SelectedEntry is { Scope: CollectionScope { IncludeSubCollections: true } })
        {
            Announce(localizer.Format("CollectionsToast_RemoveInSub", open.Name), undoAction: null, NotificationSeverity.Info);
        }
    }

    /// <summary>
    /// Moves items within a collection's manual order and tells the user, with Undo (D702).
    /// </summary>
    /// <param name="collectionId">The collection.</param>
    /// <param name="itemIds">The items to move.</param>
    /// <param name="before">The item they go in front of, or <see langword="null"/> for the end.</param>
    /// <param name="landed">Where the first of them ended up and how many items there are, for the message that is also
    /// announced, or <see langword="null"/> to say how many items moved.</param>
    /// <returns>A task that completes when the items are moved.</returns>
    public async Task ReorderAsync(Id<Collection> collectionId, IReadOnlyList<Id<MediaItem>> itemIds, Id<MediaItem>? before, (int Position, int Total)? landed = null)
    {
        if (itemIds.Count == 0)
        {
            return;
        }

        var previous = await sender.Send(new ReorderCollectionItemsCommand(collectionId, itemIds, before));
        if (previous is null)
        {
            return;
        }

        var text = landed is { } place
            ? localizer.Format("Collections_MovedTo", Format.Number(place.Position), Format.Number(place.Total))
            : itemIds.Count == 1
                ? localizer["Collections_MovedOne"]
                : localizer.Format("Collections_Moved", Format.Number(itemIds.Count));
        Tell(text, async () => await sender.Send(new RestoreCollectionOrderCommand(collectionId, previous)));
    }

    /// <summary>
    /// Clicks an entry of the submenu: a collection that holds all of the items loses them, any other gains them.
    /// </summary>
    /// <param name="choice">The collection.</param>
    /// <param name="itemIds">The items.</param>
    /// <returns>A task that completes when the change is done.</returns>
    public Task ToggleAsync(CollectionChoice choice, IReadOnlyList<Id<MediaItem>> itemIds)
    {
        ArgumentNullException.ThrowIfNull(choice);

        return choice.State == MembershipState.All
            ? RemoveAsync(choice.Collection.Id, choice.Collection.Name, itemIds)
            : AddAsync(choice.Collection.Id, choice.Collection.Name, itemIds);
    }

    /// <summary>
    /// Asks for a name, creates a collection and puts the items in it.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <returns>A task that completes when the dialog is closed.</returns>
    public async Task AddToNewAsync(IReadOnlyList<Id<MediaItem>> itemIds)
    {
        if (await manager.CreateAsync(itemIds) is { CollectionId: { } id } created)
        {
            undo = null;
            var name = (await sender.Send(new GetCollectionsQuery())).FirstOrDefault(collection => collection.Id == id)?.Name ?? string.Empty;
            notifications.Notify(new Notification(
                localizer.Format("CollectionsToast_Created", name, Format.Number(created.AddedItemIds.Count)),
                NotificationSeverity.Success,
                Key: ToastKey));
        }
    }

    /// <summary>
    /// Shows the picker with every collection, and applies what the user ticked and unticked.
    /// </summary>
    /// <param name="itemIds">The items.</param>
    /// <returns>A task that completes when the picker is closed and its changes are made.</returns>
    public async Task PickAsync(IReadOnlyList<Id<MediaItem>> itemIds)
    {
        if (itemIds.Count == 0)
        {
            return;
        }

        var all = await sender.Send(new GetCollectionsQuery());
        var held = await HeldAsync(itemIds, CancellationToken.None);
        var picker = new CollectionPickerViewModel([.. all.Select(collection => new CollectionChoice(collection, held.GetValueOrDefault(collection.Id), itemIds.Count))], localizer);
        if (!await dialogs.ShowPickerAsync(picker))
        {
            return;
        }

        var changes = picker.Changes;
        var added = new List<(Id<Collection> Id, IReadOnlyList<Id<MediaItem>> Items)>();
        var removed = new List<(Id<Collection> Id, IReadOnlyList<Id<MediaItem>> Items)>();
        Exception? failure = null;
        try
        {
            foreach (var collection in changes.Add)
            {
                added.Add((collection.Id, await sender.Send(new AddToCollectionCommand(collection.Id, itemIds))));
            }

            foreach (var collection in changes.Remove)
            {
                removed.Add((collection.Id, await sender.Send(new RemoveFromCollectionCommand(collection.Id, itemIds))));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // What was applied so far stays, and the toast and Undo below cover exactly that.
            failure = ex;
            logger?.LogWarning(ex, "Couldn't apply every change of the collection picker");
        }

        var touched = added.Count(change => change.Items.Count > 0) + removed.Count(change => change.Items.Count > 0);
        if (touched == 0)
        {
            if (failure is not null)
            {
                notifications.Notify(new Notification(localizer["CollectionsToast_PickerFailed"], NotificationSeverity.Warning, Key: ToastKey));
            }

            return;
        }

        var text = failure is not null
            ? localizer["CollectionsToast_PickerFailed"]
            : added.Count + removed.Count == 1
                ? (added.Count == 1
                    ? localizer.Format("CollectionsToast_Added", Format.Number(added[0].Items.Count), changes.Add[0].Name)
                    : localizer.Format("CollectionsToast_Removed", Format.Number(removed[0].Items.Count), changes.Remove[0].Name))
                : localizer.Format("CollectionsToast_Updated", Format.Number(touched));
        Tell(
            text,
            async () =>
            {
                foreach (var (id, items) in added.Where(change => change.Items.Count > 0))
                {
                    await sender.Send(new RemoveFromCollectionCommand(id, items));
                }

                foreach (var (id, items) in removed.Where(change => change.Items.Count > 0))
                {
                    await sender.Send(new AddToCollectionCommand(id, items));
                }
            });
    }

    /// <summary>
    /// Adds dragged items to a collection (D697): the items are resolved now, and the ones in it already are skipped.
    /// </summary>
    /// <param name="collectionId">The collection dropped on.</param>
    /// <param name="name">Its name.</param>
    /// <param name="payload">The dragged items.</param>
    /// <returns>A task that completes when the items are added.</returns>
    public async Task DropAsync(Id<Collection> collectionId, string name, ItemDragPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        await AddAsync(collectionId, name, await sender.Send(new ResolveItemSelectionQuery(payload.Selection)));
    }

    /// <summary>
    /// Gets the text of a drop on a collection: "Add 3 to Wedding".
    /// </summary>
    /// <param name="name">The collection's name.</param>
    /// <param name="payload">The dragged items.</param>
    /// <returns>The text.</returns>
    public string DropHint(string name, ItemDragPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        return payload.Count == 1
            ? localizer.Format("Collections_DropAddOne", name)
            : localizer.Format("Collections_DropAdd", Format.Number(payload.Count), name);
    }

    /// <summary>
    /// Undoes the last change, if it can still be undone.
    /// </summary>
    /// <returns>A task that completes when it is undone.</returns>
    public async Task UndoLastAsync()
    {
        if (undo is not { } action)
        {
            return;
        }

        undo = null;
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The collection may be gone by now; the user can't act on this, so it is logged rather than thrown from a command.
            logger?.LogWarning(ex, "Couldn't undo the last collection change");
        }
    }

    private async Task<Dictionary<Id<Collection>, int>> HeldAsync(IReadOnlyList<Id<MediaItem>> itemIds, CancellationToken cancellationToken) =>
        itemIds.Count == 0
            ? []
            : (await sender.Send(new GetItemCollectionsQuery(itemIds), cancellationToken)).ToDictionary(held => held.Collection.Id, held => held.MemberCount);

    private void Tell(string text, Func<Task>? undoAction) => Announce(text, undoAction, NotificationSeverity.Success);

    /// <summary>
    /// Shows a toast about a collection change, with Undo when there is something to undo. It replaces the toast before it.
    /// </summary>
    /// <param name="text">What happened.</param>
    /// <param name="undoAction">Puts the change back, or <see langword="null"/> for none.</param>
    /// <param name="severity">How the toast looks.</param>
    public void Announce(string text, Func<Task>? undoAction, NotificationSeverity severity)
    {
        undo = undoAction;
        notifications.Notify(new Notification(
            text,
            severity,
            undoAction is null ? null : new NotificationAction(localizer["Collections_Undo"], UndoCommandId),
            ToastKey));
    }
}
