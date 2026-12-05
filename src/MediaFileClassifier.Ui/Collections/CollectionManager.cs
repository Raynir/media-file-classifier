using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.DeleteParentCollection;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;
using MediaFileClassifier.UseCases.Collections.RenameCollection;
using MediaFileClassifier.UseCases.Collections.SetIncludeSubCollections;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediatR;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Creates, renames and deletes collections through their dialogs (E11-S02-T02) and keeps the navigation panel in step:
/// a new collection is selected, and deleting the open one returns the browser to All media. Deleting a collection never
/// touches its items (D023). Use it on the UI thread.
/// </summary>
/// <param name="sender">Sends the collection commands.</param>
/// <param name="dialogs">Shows the dialogs.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="navigation">The navigation panel, resolved when needed because it depends on the Collections section.</param>
/// <param name="notifications">Shows the toast after a parent collection is deleted.</param>
public sealed class CollectionManager(
    ISender sender,
    ICollectionDialogs dialogs,
    Localizer localizer,
    Func<NavigationPanelViewModel> navigation,
    INotificationService notifications)
{
    /// <summary>
    /// Opens a collection: the browser shows its items.
    /// </summary>
    /// <param name="entry">The collection's entry in the navigation panel.</param>
    public void Open(NavigationEntry entry) => navigation().Select(entry);

    /// <summary>
    /// Switches whether opening a collection shows its sub-collections' items too (E11-S04), and refreshes the panel, which
    /// gives an open view of the collection its new scope. The setting is kept with the collection.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="include">Whether to include them.</param>
    /// <returns><see langword="true"/> when the collection exists.</returns>
    public async Task<bool> SetIncludeSubCollectionsAsync(Id<Collection> id, bool include)
    {
        var exists = await sender.Send(new SetIncludeSubCollectionsCommand(id, include));
        await navigation().RefreshAsync();
        return exists;
    }

    /// <summary>
    /// Asks for a name and creates a collection, optionally with items in it, then selects it in the navigation panel.
    /// </summary>
    /// <param name="itemIds">The items to put in it at once, or <see langword="null"/> for an empty collection.</param>
    /// <returns>What was created, or <see langword="null"/> when the user cancelled.</returns>
    /// <param name="parentId">The collection to create it in (E11-S04), or <see langword="null"/> for a top-level one.</param>
    /// <param name="parentName">The parent's name, for the dialog title.</param>
    public async Task<CreateCollectionResult?> CreateAsync(IReadOnlyList<Id<MediaItem>>? itemIds = null, Id<Collection>? parentId = null, string? parentName = null)
    {
        CreateCollectionResult? created = null;
        var siblings = await NamesAsync(except: null, parentId);
        var name = new CollectionNameViewModel(
            isRename: false,
            string.Empty,
            siblings,
            async text =>
            {
                var result = await sender.Send(new CreateCollectionCommand(text, itemIds, parentId));
                if (result.Error is null && result.CollectionId is null)
                {
                    throw new InvalidOperationException(localizer["CollectionName_NoLibrary"]);
                }

                created = result.Error is null ? result : null;
                return result.Error;
            },
            localizer,
            parentName: parentName);
        if (!await dialogs.ShowNameAsync(name) || created is not { CollectionId: { } id })
        {
            return null;
        }

        var panel = navigation();
        await panel.RefreshAsync();
        panel.SelectEntry(CollectionNavigation.SectionKey, id.ToString());
        return created;
    }

    /// <summary>
    /// Asks for a new name for a collection and renames it.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="currentName">Its name now, which the dialog starts with.</param>
    /// <returns><see langword="true"/> when it was renamed.</returns>
    public async Task<bool> RenameAsync(Id<Collection> id, string currentName)
    {
        var siblings = await NamesAsync(except: id);
        var name = new CollectionNameViewModel(
            isRename: true,
            currentName,
            siblings,
            async text =>
            {
                var result = await sender.Send(new RenameCollectionCommand(id, text));
                if (result.Error is null && !result.Renamed)
                {
                    // Deleted in the meantime, e.g. from another window.
                    throw new InvalidOperationException(localizer["CollectionName_Gone"]);
                }

                return result.Error;
            },
            localizer);
        if (!await dialogs.ShowNameAsync(name))
        {
            return false;
        }

        await navigation().RefreshAsync();
        return true;
    }

    /// <summary>
    /// Asks whether to delete a collection and deletes it; its items stay in the library. A collection with
    /// sub-collections also asks whether they move up one level or go too (E11-S04-T04, D709, D710), and a toast says
    /// what happened, including which moved collections got a numbered name.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="name">Its name.</param>
    /// <returns><see langword="true"/> when it was deleted.</returns>
    public async Task<bool> DeleteAsync(Id<Collection> id, string name)
    {
        // The counts come from the library, not the panel's debounced ones, so the question is right after a recent add.
        var node = Find(await sender.Send(new GetCollectionTreeQuery()), id);
        var confirmation = new DeleteCollectionViewModel(
            name,
            node?.Collection.ItemCount ?? 0,
            localizer,
            node?.Children.Count ?? 0,
            node?.DescendantCount ?? 0);
        if (!await dialogs.ConfirmDeleteAsync(confirmation))
        {
            return false;
        }

        var mode = confirmation.DeleteSubCollections ? SubCollectionsOnDelete.Delete : SubCollectionsOnDelete.MoveUp;
        CollectionDeleteResult result;
        try
        {
            result = await sender.Send(new DeleteParentCollectionCommand(id, mode));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            notifications.Notify(new Notification(localizer.Format("CollectionsToast_DeleteFailed", exception.Message), NotificationSeverity.Warning));
            await navigation().RefreshAsync();
            return false;
        }

        // The open collection, or an ancestor of it, may be the one that went; the panel then selects All media.
        await navigation().RefreshAsync();
        if (result.Deleted && confirmation.HasSubCollections)
        {
            notifications.Notify(new Notification(Summary(name, result), NotificationSeverity.Success));
        }

        return result.Deleted;
    }

    private static CollectionTreeNode? Find(IReadOnlyList<CollectionTreeNode> roots, Id<Collection> id)
    {
        Stack<CollectionTreeNode> pending = new(roots);
        while (pending.TryPop(out var node))
        {
            if (node.Collection.Id == id)
            {
                return node;
            }

            foreach (var child in node.Children)
            {
                pending.Push(child);
            }
        }

        return null;
    }

    private string Summary(string name, CollectionDeleteResult result)
    {
        var deletedSubs = result.DeletedIds.Count - 1;
        if (deletedSubs > 0)
        {
            return deletedSubs == 1
                ? localizer.Format("CollectionsToast_DeletedAllOne", name)
                : localizer.Format("CollectionsToast_DeletedAll", name, Format.Number(deletedSubs));
        }

        return result.Renamed.Count switch
        {
            0 => localizer.Format("CollectionsToast_DeletedMoved", name),
            1 => localizer.Format("CollectionsToast_DeletedMovedRenamedOne", name, result.Renamed[0].NewName),
            _ => localizer.Format(
                "CollectionsToast_DeletedMovedRenamed",
                name,
                Format.Number(result.Renamed.Count),
                string.Join(", ", result.Renamed.Select(rename => rename.NewName))),
        };
    }

    // Names are unique among siblings (D689, E11-S04): the ones taken under the parent, or beside the collection being renamed.
    private async Task<IReadOnlyList<string>> NamesAsync(Id<Collection>? except, Id<Collection>? parentId = null)
    {
        var all = await sender.Send(new GetCollectionsQuery());
        if (except is { } renamed)
        {
            parentId = all.FirstOrDefault(collection => collection.Id == renamed)?.ParentId;
        }

        return [.. all.Where(collection => collection.Id != except && collection.ParentId == parentId).Select(collection => collection.Name)];
    }
}
