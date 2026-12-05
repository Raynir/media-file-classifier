using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Collections.CreateCollection;
using MediaFileClassifier.UseCases.Collections.DeleteCollection;
using MediaFileClassifier.UseCases.Collections.GetCollections;
using MediaFileClassifier.UseCases.Collections.RenameCollection;
using MediaFileClassifier.UseCases.Collections.SetIncludeSubCollections;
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
public sealed class CollectionManager(ISender sender, ICollectionDialogs dialogs, Localizer localizer, Func<NavigationPanelViewModel> navigation)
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
    /// Asks whether to delete a collection and deletes it; its items stay in the library.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="name">Its name.</param>
    /// <returns><see langword="true"/> when it was deleted.</returns>
    public async Task<bool> DeleteAsync(Id<Collection> id, string name)
    {
        // The count comes from the library, not the panel's debounced one, so the question is right after a recent add.
        var summaries = await sender.Send(new GetCollectionsQuery());
        var itemCount = summaries.FirstOrDefault(collection => collection.Id == id)?.ItemCount ?? 0;
        if (!await dialogs.ConfirmDeleteAsync(new DeleteCollectionViewModel(name, itemCount, localizer)))
        {
            return false;
        }

        bool deleted;
        try
        {
            deleted = await sender.Send(new DeleteCollectionCommand(id));
        }
        catch (InvalidOperationException)
        {
            // A collection with sub-collections (E11-S04) can't be deleted this way yet.
            deleted = false;
        }

        // The open collection may be the one that went; the panel then selects All media.
        await navigation().RefreshAsync();
        return deleted;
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
