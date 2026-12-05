using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Collections;
using MediaFileClassifier.Ui.ViewModels.Navigation;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;
using MediaFileClassifier.UseCases.Collections.MoveCollection;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Gives a collection another parent (E11-S04-T02, D707): by dropping it in the navigation panel or with "Move to…". It
/// tells the user in a toast, with Undo when it moved, and never renames on a name clash. Moving doesn't change the items,
/// covers or order of any collection. Use it on the UI thread.
/// </summary>
/// <param name="sender">Sends the collection use cases.</param>
/// <param name="dialogs">Shows the "Move to…" picker.</param>
/// <param name="membership">Shows the toast and keeps the Undo.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="navigation">The navigation panel, refreshed after a move.</param>
/// <param name="logger">Logs a move that failed.</param>
public sealed class CollectionMover(
    ISender sender,
    ICollectionDialogs dialogs,
    CollectionMembership membership,
    Localizer localizer,
    Func<NavigationPanelViewModel> navigation,
    ILogger<CollectionMover>? logger = null)
{
    /// <summary>
    /// Asks where to move a collection with the "Move to…" picker and moves it there.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="name">Its name.</param>
    /// <returns><see langword="true"/> when it was moved.</returns>
    public async Task<bool> MoveToAsync(Id<Collection> id, string name)
    {
        var tree = await sender.Send(new GetCollectionTreeQuery());
        var picker = new MoveCollectionViewModel(id, name, tree, localizer);
        if (!await dialogs.ShowMoveAsync(picker))
        {
            return false;
        }

        return await MoveAsync(id, name, picker.ChosenParentId, picker.ChosenParentName);
    }

    /// <summary>
    /// Moves a collection into another one, or to the top level.
    /// </summary>
    /// <param name="id">The collection.</param>
    /// <param name="name">Its name.</param>
    /// <param name="parentId">The new parent, or <see langword="null"/> for the top level.</param>
    /// <param name="parentName">The new parent's name, for the toast; <see langword="null"/> for the top level.</param>
    /// <returns><see langword="true"/> when it was moved.</returns>
    public async Task<bool> MoveAsync(Id<Collection> id, string name, Id<Collection>? parentId, string? parentName)
    {
        MoveCollectionResult result;
        try
        {
            result = await sender.Send(new MoveCollectionCommand(id, parentId));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            logger?.LogWarning(exception, "Couldn't move a collection");
            membership.Announce(localizer.Format("CollectionsToast_MoveFailed", exception.Message), undoAction: null, NotificationSeverity.Warning);
            await RefreshAsync();
            return false;
        }

        await RefreshAsync();
        switch (result.Outcome)
        {
            case CollectionMoveOutcome.Moved:
                var previous = result.PreviousParentId;
                membership.Announce(
                    parentId is null
                        ? localizer.Format("CollectionsToast_MovedTop", name)
                        : localizer.Format("CollectionsToast_Moved", name, parentName ?? string.Empty),
                    () => UndoAsync(id, previous),
                    NotificationSeverity.Success);
                if (parentId is { } parent && navigation().FindCollection(parent) is { } target)
                {
                    // Shows where it went.
                    target.IsExpanded = true;
                }

                return true;
            case CollectionMoveOutcome.NameTaken:
                membership.Announce(
                    parentId is null
                        ? localizer.Format("CollectionsToast_MoveTakenTop", name)
                        : localizer.Format("CollectionsToast_MoveTaken", parentName ?? string.Empty, name),
                    undoAction: null,
                    NotificationSeverity.Warning);
                return false;
            case CollectionMoveOutcome.Cycle:
                membership.Announce(localizer["Collections_MoveCycle"], undoAction: null, NotificationSeverity.Warning);
                return false;
            case CollectionMoveOutcome.Unchanged:
                return false;
            default:
                membership.Announce(
                    localizer.Format("CollectionsToast_MoveFailed", localizer["CollectionsToast_MoveGone"]),
                    undoAction: null,
                    NotificationSeverity.Warning);
                return false;
        }
    }

    private async Task UndoAsync(Id<Collection> id, Id<Collection>? previous)
    {
        var result = await sender.Send(new MoveCollectionCommand(id, previous));
        await RefreshAsync();
        if (!result.Moved && result.Outcome != CollectionMoveOutcome.Unchanged)
        {
            throw new InvalidOperationException(localizer["CollectionsToast_MoveGone"]);
        }
    }

    private async Task RefreshAsync() => await navigation().RefreshAsync();
}
